using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    // An InlineTok method operand refers to the metadata declaration and
    // its complete instantiation. It is independent of the selected body.
    private readonly HashSet<MethodInfo> _methodHandleRows = new();
    internal readonly Dictionary<string, MethodInfo> MethodHandleTargets = new(StringComparer.Ordinal);
    internal readonly Dictionary<(Module, MethodDefinitionHandle), string> CurrentMethodHandles = new();
    internal List<(string Assembly, string Symbol)>? AssemblyEntryPoints { get; private set; }

    // The PE entry token, including a compiler-generated async Main wrapper,
    // identifies a method regardless of its name, accessibility or signature.
    private static MethodDefinitionHandle ManagedEntryToken(Module module)
    {
        var header = module.PE.PEHeaders.CorHeader;
        if (header is null || header.EntryPointTokenOrRelativeVirtualAddress == 0
            || (header.Flags & CorFlags.NativeEntryPoint) != 0)
            return default;
        var token = System.Reflection.Metadata.Ecma335.MetadataTokens.EntityHandle(header.EntryPointTokenOrRelativeVirtualAddress);
        if (token.Kind != HandleKind.MethodDefinition || token.IsNil)
            throw new NotSupportedException($"Unsupported managed entry point token in '{module.AssemblyName}': {token.Kind}.");
        return (MethodDefinitionHandle)token;
    }

    private void ReachAssemblyEntryPoints()
    {
        if (AssemblyEntryPoints is not null) return;
        AssemblyEntryPoints = new();
        foreach (var module in Modules)
        {
            var handle = ManagedEntryToken(module);
            if (handle.IsNil) continue;
            var owner = module.Reader.GetMethodDefinition(handle).GetDeclaringType();
            GetClass(module, owner).EnsureMembers();
            if (!module.MethodMap.TryGetValue(handle, out var target))
                throw new NotSupportedException($"Missing entry method in '{module.AssemblyName}'.");
            ReachMethodHandleTarget(target);
            string symbol = MethodHandleSymbol(target);
            MethodHandleTargets.TryAdd(symbol, target);
            AssemblyEntryPoints.Add((module.AssemblyName, symbol));
        }
    }

    // Like NativeAOT's MethodBaseGetCurrentMethodThunk, identify the IL caller
    // by its typical MethodDef, independently of code sharing and inlining.
    private void ReachCurrentMethod(MethodInfo caller)
    {
        var owner = caller.DeclaringClass;
        if (owner.GenericArity != 0)
        {
            string key = GenericDefinitionKey(caller.Module, owner.Handle);
            NoteTypeofOpenGenericDef(key, ResolveOpenGenericDefKind(caller.Module, owner.Handle),
                GenericParamNames(caller.Module, owner.Handle));
            _reflectionDefinitionMemberOwners.Add(key);
            return;
        }
        NoteReflectionMetadataOwner(owner);
        if (GenericParameterCount(caller) != 0)
            _reflectionListedDefinitions.Add((owner, caller.Handle));
        else
        {
            ListReflectionRow(caller);
            _reflectionNamedSelections.Add(caller);
            if (caller.Name is ".ctor" or ".cctor")
                _reflectionConstructedOwners.Add(owner);
        }
    }

    internal string NoteCurrentMethod(MethodInfo caller)
    {
        if (caller.DeclaringClass.GenericArity == 0 && GenericParameterCount(caller) == 0)
            return NoteMethodHandle(caller);
        string symbol = $"currentmethod_{caller.Module.Index}_{MetadataTokens.GetRowNumber(caller.Handle)}";
        if (Phase == EmitPhase.Emission)
            lock (CurrentMethodHandles)
                CurrentMethodHandles.TryAdd((caller.Module, caller.Handle), symbol);
        return symbol;
    }

    private void ReachMethodHandle(MethodInfo caller, EntityHandle handle)
    {
        var target = ResolveMethodHandle(caller.Module, handle, caller.Context, caller.DeclaringClass);
        if (target is not null)
            ReachMethodHandleTarget(target);
    }

    private void ReachMethodHandleTarget(MethodInfo target)
    {
        if (IsCanonicalMethod(target) || !_methodHandleRows.Add(target))
            return;

        var owner = target.DeclaringClass;
        NoteReflectionMetadataOwner(owner);
        ListReflectionRow(target);
        _reflectionNamedSelections.Add(target);
        NoteTypeIdentityClosure(TypeDesc.MakeClass(owner));
        foreach (var arg in target.Context.MethodArgs)
            NoteTypeIdentityClosure(arg);
        ReachHandleTarget(target);
    }

    private void ReachHandleTarget(MethodInfo target)
    {
        if (target.Name == ".ctor" && !target.IsStatic
            && (target.Attributes & System.Reflection.MethodAttributes.RTSpecialName) != 0)
            ConstructSelected(target);
        else
            InvokeTarget(target);
    }

    internal static string MethodHandleSymbol(MethodInfo method) => "methodhandle_" + method.CppName;

    internal string NoteMethodHandle(MethodInfo method)
    {
        string symbol = MethodHandleSymbol(method);
        if (Phase == EmitPhase.Emission)
        {
            lock (MethodHandleTargets)
                MethodHandleTargets.TryAdd(symbol, method);
        }
        return symbol;
    }
}

internal sealed partial class CppEmitter
{
    private sealed partial class TypeMetadataEmitter
    {
        private readonly HashSet<string> _emittedHandles = new(StringComparer.Ordinal);

        // Write the factory beside the actual row. Constructor data in
        // particular can have internal linkage in a different metadata TU.
        private void EmitMethodHandle(MethodInfo target, string address)
        {
            if (target.DeclaringClass.GenericArity == 0 &&
                _c.CurrentMethodHandles.TryGetValue((target.Module, target.Handle), out var current))
                EmitHandleFactory(current, address, definition: true);
            if (_c.MethodHandleTargets.Count == 0)
                return;
            string symbol = Compilation.MethodHandleSymbol(target);
            if (_c.MethodHandleTargets.ContainsKey(symbol))
                EmitHandleFactory(symbol, address,
                    target.Context.MethodArgs.Length == 0 && target.Signature.GenericParameterCount != 0);
        }

        private void EmitHandleFactory(string symbol, string address, bool definition)
        {
            if (!_emittedHandles.Add(symbol))
                return;
            string signature = $"Dn2CppMethodRef* {symbol}()";
            _o.Header.AppendLine(signature + ";");
            _sb.AppendLine(signature);
            _sb.AppendLine("{");
            _sb.AppendLine($"    return dn2cpp_methodref_for_token(Dn2CppMetadataHandle<Dn2CppMethodInfo>::from_raw({address}), {(definition ? 1 : 0)});");
            _sb.AppendLine("}");
        }

        private void CompleteMethodHandles()
        {
            foreach (var (symbol, target) in _c.MethodHandleTargets.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (_emittedHandles.Contains(symbol))
                    continue;
                string address = RetainedRuntimeRow(target.DeclaringClass, target, "tokenrow_" + target.CppName);
                EmitMethodHandle(target, address);
            }
            foreach (var symbol in _c.CurrentMethodHandles.Values)
                if (!_emittedHandles.Contains(symbol))
                    throw new InvalidOperationException($"Missing caller definition for {symbol}.");
            if (_c.AssemblyEntryPoints is { } entries)
            {
                const string signature = "Dn2CppObject* dn2cpp_assembly_entry_point(Dn2CppObject* assembly)";
                _o.Header.AppendLine(signature + ";");
                _sb.AppendLine(signature);
                _sb.AppendLine("{");
                _sb.AppendLine("    const char* name = dn2cpp_asm_name(dn2cpp_null_check(assembly));");
                foreach (var (assembly, symbol) in entries)
                    _sb.AppendLine($"    if (std::strcmp(name, {CppUtf8Literal(assembly)}) == 0) return (Dn2CppObject*){symbol}();");
                _sb.AppendLine("    return nullptr;");
                _sb.AppendLine("}");
            }
        }
    }
}

internal sealed partial class MethodCompiler
{
    private (ClassInfo Type, FieldInfo Field) MethodHandleLayout()
    {
        var type = Comp.CoreLibSystemType("RuntimeMethodHandle")
            ?? throw new NotSupportedException("Missing System.RuntimeMethodHandle");
        Comp.EnsureCompleted(type);
        var field = type.Fields.SingleOrDefault(f => !f.IsStatic && f.Name == "m_value"
            && f.Type.Class?.FullName == "System.IRuntimeMethodInfo")
            ?? throw new NotSupportedException("Unexpected RuntimeMethodHandle layout");
        Comp.NoteForceEmit(type);
        return (type, field);
    }

    // Use CoreLib's one-reference value type so copies, local variables,
    // boxing and GC scanning preserve the interned reflection member.
    private void PushMethodHandle(string member)
    {
        var (type, field) = MethodHandleLayout();
        string temp = NewTemp(type.CppStructName);
        Emit($"{temp}.{field.CppAccess} = ({CppTypes.FieldOf(field)})({member});");
        PushEntry(new StackEntry(temp, StackKind.Struct, type.CppStructName) { StaticType = TypeDesc.MakeClass(type) });
    }

    private void LoadMethodToken(EntityHandle handle)
    {
        var target = Comp.ResolveMethodHandle(_module, handle, _method.Context, _method.DeclaringClass)
            ?? throw new NotSupportedException($"Cannot resolve method token in {_method.DeclaringClass.FullName}.{_method.Name}");
        if (SharedTrial && Compilation.IsCanonicalMethod(target))
            ThrowSharedTaint("type-identity", "instantiated method handle");
        PushMethodHandle(Comp.NoteMethodHandle(target) + "()");
    }

    private void MethodFromHandle(bool scoped)
    {
        string scope = scoped ? Cast(Pop(), "const Dn2CppTypeInfo*") : "nullptr";
        var value = Pop();
        var (type, field) = MethodHandleLayout();
        if (value.Kind != StackKind.Struct || value.CppType != type.CppStructName)
            throw new NotSupportedException($"GetMethodFromHandle requires a RuntimeMethodHandle, got {value.CppType}");
        string member = $"(Dn2CppMethodRef*)({StructLValue(value)}.{field.CppAccess})";
        Push(StackKind.Ref, "Dn2CppObject*",
            $"(Dn2CppObject*)dn2cpp_methodref_from_handle({member}, {scope}, {(scoped ? 1 : 0)})");
    }
}
