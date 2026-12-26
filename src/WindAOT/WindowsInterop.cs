using Mono.Cecil;
using System.Text;

namespace WindAOT;

internal sealed partial class Compiler
{
    private readonly SortedSet<string> windowsImports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (DispatchSite Site, string Name)> callbacks = [];
    internal static bool SafeHandle(TypeReference t) => t.FullName is "System.Runtime.InteropServices.SafeHandle"
        or "Microsoft.Win32.SafeHandles.SafeFileHandle" or "Microsoft.Win32.SafeHandles.SafeWaitHandle"
        or "Microsoft.Win32.SafeHandles.SafeHandleZeroOrMinusOneIsInvalid";

    internal string WindowsFunction(MethodDefinition def)
    {
        var info = def.PInvokeInfo;
        windowsImports.Add(info.Module.Name + "!" + info.EntryPoint);
        var dllError = Describe(SystemType("System.DllNotFoundException")).Name;
        var entryError = Describe(SystemType("System.EntryPointNotFoundException")).Name;
        var suffix = info.IsNoMangle ? "0" : info.IsCharSetUnicode || info.IsCharSetAuto ? "'W'" : "'A'";
        return $"win_import({Quoted(info.Module.Name)}, {Quoted(info.EntryPoint)}, {suffix}, {dllError}, {entryError})";
    }

    internal string Callback(TypeReference delegateType, string arg)
    {
        string key = delegateType.Key();
        if (!callbacks.TryGetValue(key, out var callback))
        {
            var invoke = delegateType.Definition().Methods.Single(m => m.Name == "Invoke");
            DelegateInvoke(invoke, new Binding(delegateType));
            callback = (invokes[key], "native_cb" + callbacks.Count);
            callbacks.Add(key, callback);
        }
        return $"bind_callback({arg}, {callback.Name}_slots, 64u)";
    }

    private void WriteCallbacks(StringBuilder sb)
    {
        foreach (var (site, name) in callbacks.Values)
        {
            string p = string.Join(", ", site.Parameters.Select((t, i) => $"{NativeScalar(t, true)} p{i}"));
            string a = string.Concat(site.Parameters.Select((t, i) => $", {ReadValue(t, $"p{i}")}"));
            sb.AppendLine($"WA_API CallbackSlot {name}_slots[64] = {{}};");
            sb.AppendLine($"template<unsigned N> static {NativeScalar(site.Result, true)} {DelegateConvention(site.Binding.Owner)}{name}({p}) {{");
            sb.AppendLine("    ManagedExecution callback_execution;");
            sb.AppendLine($"    return {site.Name}({name}_slots[N].object{a});");
            sb.AppendLine("}");
            sb.AppendLine($"static struct {name}_setup {{ {name}_setup() {{");
            for (int i = 0; i < 64; ++i)
                sb.AppendLine($"    {name}_slots[{i}].function = reinterpret_cast<uintptr_t>(&{name}<{i}>);");
            sb.AppendLine($"}} }} {name}_init;");
        }
    }

    internal record NativeField(TypeReference Type, int Managed, int Native, int Size, int Length, bool Wide);
    internal record NativeLayout(int Size, List<NativeField> Fields);
    private readonly Dictionary<string, NativeLayout> nativeLayouts = [];

    internal NativeLayout WinLayout(TypeReference type)
    {
        if (nativeLayouts.TryGetValue(type.Key(), out var existing)) return existing;
        var def = type.Definition();
        if (Category(type) != Kind.Value || def.IsExplicitLayout) return new NativeLayout(SizeOf(type), []);
        var layout = Describe(type);
        int cursor = 0, alignment = 1, pack = def.PackingSize > 0 ? def.PackingSize : 8;
        List<NativeField> fields = [];
        bool conversion = false;
        foreach (var f in def.Fields.Where(f => !f.IsStatic))
        {
            var (managedOffset, t) = layout.Fields[f.Name];
            bool wide = f.MarshalInfo?.NativeType == NativeType.LPWStr ||
                f.MarshalInfo?.NativeType != NativeType.LPStr && (def.IsUnicodeClass || def.IsAutoClass);
            int n = f.MarshalInfo is FixedSysStringMarshalInfo s ? s.Size : 0;
            int size = n > 0 ? n * (wide ? 2 : 1)
                : t.MetadataType == MetadataType.Boolean && f.MarshalInfo?.NativeType is not (NativeType.U1 or NativeType.I1) ? 4
                : SizeOf(t);
            int align = Math.Min(pack, n > 0 ? wide ? 2 : 1 : size == SizeOf(t) ? AlignmentOf(t) : size);
            alignment = Math.Max(alignment, align);
            cursor = Target.Align(cursor, align);
            fields.Add(new NativeField(t, managedOffset, cursor, size, n, wide));
            conversion |= cursor != managedOffset || size != SizeOf(t) || Category(t) == Kind.Reference;
            cursor += size;
        }
        int bytes = Math.Max(Target.Align(cursor, alignment), Math.Max(1, def.ClassSize));
        return nativeLayouts[type.Key()] = new NativeLayout(bytes, conversion ? fields : []);
    }
}

internal sealed partial class MethodEmitter
{
    private void WindowsImport(MethodDefinition method, Value[] args)
    {
        Init(method.DeclaringType);
        var info = method.PInvokeInfo;
        var result = method.ReturnType;
        bool isVoid = result.MetadataType == MetadataType.Void;
        var temp = isVoid ? default : Temp(result);
        var types = method.Parameters.Select(p => p.ParameterType).ToArray();
        var parameters = new List<string>();
        var after = new List<string>();
        string id = "win_" + serial++;
        // Limit native temporaries to this invocation, including on exceptional edges.
        Line("{");
        Line($"static uintptr_t {id} = 0;");
        Line($"if (!{id}) {id} = {c.WindowsFunction(method)};");
        Check();
        for (int i = 0; i < args.Length; ++i)
        {
            var type = types[i];
            var arg = args[i];
            var p = method.Parameters[i];
            string name = arg.Name, local = id + "_a" + i;
            if (type.MetadataType == MetadataType.String)
            {
                bool unicode = p.MarshalInfo?.NativeType == NativeType.LPWStr || p.MarshalInfo?.NativeType != NativeType.LPStr &&
                    (info.IsCharSetUnicode || info.IsCharSetAuto);
                parameters.Add(unicode ? $"reinterpret_cast<uintptr_t>(wptr({name}))" :
                    $"({name} ? reinterpret_cast<uintptr_t>(narrow({name}, CP_ACP).c_str()) : 0)");
            }
            else if (type.IsArray)
                parameters.Add($"({name} ? reinterpret_cast<uintptr_t>(data({name})) : 0)");
            else if (Compiler.SafeHandle(type)) parameters.Add($"safe_value({name})");
            else if (type.FullName == "System.Text.StringBuilder")
            {
                Line($"std::vector<wchar_t> {local}({name} ? load<uint32_t>(data({name}) + sizeof(Ref)) + 1u : 1u);");
                parameters.Add($"({name} ? reinterpret_cast<uintptr_t>({local}.data()) : 0)");
                after.Add($"if ({name}) store<Ref>(data({name}), from_wide({local}.data()));");
            }
            else if (type is ByReferenceType byRef)
            {
                var item = byRef.ElementType;
                var layout = c.WinLayout(item);
                if (item.MetadataType == MetadataType.Boolean)
                {
                    Line($"uint32_t {local} = load<byte>({name});");
                    parameters.Add($"addr({local})");
                    after.Add($"store<byte>({name}, {local} != 0);");
                }
                else if (layout.Fields.Count == 0) parameters.Add(Pointer(arg));
                else
                {
                    Line($"alignas(16) byte {local}[{layout.Size}]{{}};");
                    MarshalFields(layout, name, local, after);
                    parameters.Add(local);
                }
            }
            else if (c.Category(type) == Kind.Reference && Meta.Delegate(type))
            {
                Line($"uintptr_t {local} = {c.Callback(type, name)};");
                Check();
                parameters.Add(local);
            }
            else if (c.Category(type) == Kind.Reference) throw new Diagnostic($"Unsupported Windows import parameter '{type}' in {method}.");
            else parameters.Add(As(arg, type));
        }
        bool blocking = info.EntryPoint.StartsWith("Uia", StringComparison.Ordinal) || info.EntryPoint is "ReadFile" or "WriteFile" or "FlushFileBuffers" or "WaitForSingleObject" or
            "WaitForMultipleObjects" or "GetMessageW" or "MsgWaitForMultipleObjectsEx" or "Sleep" or "waveOutReset" or "waveOutClose";
        if (blocking) Line($"NativeWait {id}_wait;");
        if (info.SupportsLastError) Line("SetLastError(0);");
        if (c.Win32 && (info.IsCallConvFastcall || info.IsCallConvThiscall))
            throw new Diagnostic($"Unsupported Win32 import convention on '{method}'.");
        string convention = !c.Win32 ? "" : info.IsCallConvCdecl ? "__cdecl " : "__stdcall ";
        var call = c.IndirectExpression(id, result, types, parameters, true, convention);
        if (isVoid) Line(call + ";");
        else Line($"auto {id}_r = {call};");
        if (info.SupportsLastError) Line("last_win_error = GetLastError();");
        if (blocking) Line($"{id}_wait.resume();");
        if (!isVoid)
        {
            if (Compiler.SafeHandle(result))
            {
                c.Constructed(result);
                Line($"{temp.Name} = safe_handle({c.Describe(result).Name}, {id}_r, true);");
            }
            else if (result.MetadataType == MetadataType.Boolean) Line($"{temp.Name} = {id}_r != 0;");
            else if (c.Category(result) == Kind.Reference) throw new Diagnostic($"Unsupported Windows import result '{result}'.");
            else Line($"{temp.Name} = {c.ReadValue(result, id + "_r")};");
            stack.Add(temp);
        }
        foreach (string statement in after) Line(statement);
        Line("}");
        Check();
    }

    private void MarshalFields(Compiler.NativeLayout layout, string source, string buffer, List<string> after)
    {
        foreach (var f in layout.Fields)
        {
            string field = $"({source} + {f.Managed})", native = $"({buffer} + {f.Native})";
            string obj = $"load<Ref>({field})";
            if (f.Type.MetadataType == MetadataType.String)
            {
                if (f.Length != 0)
                {
                    if (!f.Wide) throw new Diagnostic("ANSI fixed string fields require an explicit converter.");
                    Line($"if ({obj}) std::memcpy({native}, data({obj}), std::min(size_t({obj}->length), size_t({f.Length - 1})) * 2);");
                    after.Add($"store<Ref>({field}, from_wide(reinterpret_cast<const wchar_t*>({native}), wcsnlen(reinterpret_cast<const wchar_t*>({native}), {f.Length}u)));");
                }
                else if (f.Wide) Line($"store<const wchar_t*>({native}, wptr({obj}));");
                else
                {
                    string name = "encoded_" + serial++;
                    Line($"auto {name} = narrow({obj}, CP_ACP);");
                    Line($"store<const char*>({native}, {obj} ? {name}.c_str() : nullptr);");
                }
            }
            else if (c.Category(f.Type) == Kind.Reference && Meta.Delegate(f.Type))
            {
                Line($"store<uintptr_t>({native}, {c.Callback(f.Type, obj)});");
                Check();
            }
            else if (f.Type.MetadataType == MetadataType.Boolean && f.Size == 4)
            {
                Line($"store<uint32_t>({native}, load<byte>({field}));");
                after.Add($"store<byte>({field}, load<uint32_t>({native}) != 0);");
            }
            else if (!PlainData(f.Type)) throw new Diagnostic($"Unsupported native field '{f.Type}'.");
            else
            {
                Line($"std::memcpy({native}, {field}, {f.Size}u);");
                after.Add($"std::memcpy({field}, {native}, {f.Size}u);");
            }
        }
    }
}
