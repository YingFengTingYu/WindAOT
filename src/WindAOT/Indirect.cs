using Mono.Cecil;
using Mono.Cecil.Cil;

namespace WindAOT;

internal sealed partial class Compiler
{
    internal string NativeScalar(TypeReference t, bool winBool = false)
    {
        if (winBool && t.MetadataType == MetadataType.Boolean) return "uint32_t";
        if (Category(t) == Kind.Reference) return "uintptr_t";
        if (Category(t) == Kind.Value)
        {
            var layout = Describe(t);
            if (layout.References.Count != 0 || layout.Interior.Count != 0)
                throw new Diagnostic($"By-value native call contains managed references: '{t}'.");
        }
        return Storage(t);
    }

    internal string IndirectExpression(string function, TypeReference result, IReadOnlyList<TypeReference> parameters,
        IEnumerable<string> arguments, bool winBool = false, string convention = "")
    {
        string pointer = NativeScalar(result, winBool) + "(" + convention + "*)(" + string.Join(", ", parameters.Select(p => NativeScalar(p, winBool))) + ")";
        return $"reinterpret_cast<{pointer}>({function})({string.Join(", ", arguments)})";
    }

    internal bool Win32 => Windows && Target.Name == "x86";

    private static string Conv(string? name) => name switch
    {
        null or "CallConvStdcall" or "CallConvMemberFunction" => "__stdcall ",
        "CallConvCdecl" => "__cdecl ",
        _ => throw new Diagnostic($"Unsupported Win32 calling convention '{name}'.")
    };

    internal string EntryConvention(MethodDefinition method)
    {
        if (!Win32 || !Unmanaged(method)) return "";
        var attr = method.CustomAttributes.First(a => a.AttributeType.Name == "UnmanagedCallersOnlyAttribute");
        var callConv = attr.Fields.Where(f => f.Name == "CallConvs")
            .SelectMany(f => (CustomAttributeArgument[])f.Argument.Value)
            .Select(a => ((TypeReference)a.Value).Name)
            .FirstOrDefault(name => name != "CallConvSuppressGCTransition");
        return Conv(callConv);
    }

    private string DelegateConvention(TypeReference type)
    {
        if (!Win32) return "";
        var attr = type.Definition().CustomAttributes.FirstOrDefault(a =>
            a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedFunctionPointerAttribute");
        return (attr == null ? 1 : Convert.ToInt32(attr.ConstructorArguments[0].Value)) switch
        {
            1 or 3 => "__stdcall ",
            2 => "__cdecl ",
            _ => throw new Diagnostic($"Unsupported Win32 delegate calling convention on '{type}'.")
        };
    }

    internal string PointerConvention(CallSite site)
    {
        if (!Win32) return "";
        if (site.CallingConvention == MethodCallingConvention.Unmanaged)
        {
            for (var result = site.ReturnType; result is OptionalModifierType mod; result = mod.ElementType)
                if (mod.ModifierType.Name != "CallConvSuppressGCTransition") return Conv(mod.ModifierType.Name);
            return "__stdcall ";
        }
        return site.CallingConvention switch
        {
            MethodCallingConvention.Default or MethodCallingConvention.C => "__cdecl ",
            MethodCallingConvention.StdCall => "__stdcall ",
            _ => throw new Diagnostic($"Unsupported Win32 indirect calling convention '{site.CallingConvention}'.")
        };
    }

    internal static bool Unmanaged(MethodDefinition method) => method.HasCustomAttributes &&
        method.CustomAttributes.Any(a => a.AttributeType.FullName == "System.Runtime.InteropServices.UnmanagedCallersOnlyAttribute");
}

internal sealed partial class MethodEmitter
{
    private void IndirectCall(CallSite site)
    {
        if (site.HasThis || site.CallingConvention == MethodCallingConvention.VarArg)
            throw new Diagnostic($"Unsupported indirect calling convention '{site}'.");
        if (!c.Windows && c.Target.Name == "x86" && site.CallingConvention == MethodCallingConvention.StdCall)
            throw new Diagnostic("32-bit stdcall requires a platform-specific thunk.");
        var function = Pop();
        var types = site.Parameters.Select(p => Bind(p.ParameterType)).ToArray();
        var result = Bind(site.ReturnType);
        if (function.Token != null || c.Category(result) == Kind.Reference || types.Any(t => c.Category(t) == Kind.Reference))
            throw new Diagnostic($"Expected an unmanaged function pointer with blittable parameters at '{site}'.");
        var args = Pop(types.Length);
        var fn = As(function, Core.IntPtr);
        Guard($"!{fn}", "NullReferenceException");
        var call = c.IndirectExpression(fn, result, types, args.Select((a, i) => As(a, types[i])), convention: c.PointerConvention(site));
        Push(result, c.ReadValue(result, call));
        Check();
    }

    private void LoadFunction(MethodReference method, bool virt)
    {
        var binding = plan.Context.For(method);
        if (virt) NotNull(Pop());
        if (!virt && !binding.Owner.Framework() && (Compiler.Unmanaged(method.Definition()) ||
            current.Next?.OpCode.Code != Code.Newobj && method.Definition().IsStatic))
        {
            var fn = c.Request(method.Definition(), binding);
            Push(Core.IntPtr, $"reinterpret_cast<uintptr_t>(&{fn.Name})");
            return;
        }
        int id = c.Function(method, binding, virt);
        stack.Add(new Value(Core.IntPtr, id.ToString(), "function"));
    }
}
