using System.Reflection;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal MethodInfo? AppDomainProcessExit { get; private set; }

    // The runtime is the only caller of this CoreLib shutdown entry. Root it
    // with the real event accessor, leaving subscription, removal, snapshot
    // dispatch and the sender/arguments to CoreLib.
    private void NoteProcessExit(MethodInfo add)
    {
        var domain = add.DeclaringClass;
        if (AppDomainProcessExit is not null || add.Module.AssemblyName != "System.Private.CoreLib"
            || domain.Module != add.Module || domain.FullName != "System.AppDomain"
            || add.Attributes != (MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName)
            || add.Signature.Header.RawValue != 0x20 || !add.Signature.ReturnType.IsVoid
            || add.Signature.ParameterTypes is not [{ Class: { FullName: "System.EventHandler" } handler }]
            || handler.Module != add.Module)
            return;
        AppDomainProcessExit = domain.EnsureMembers().Methods.SingleOrDefault(m =>
            m.Name == "OnProcessExit" && m.DeclaringClass == domain && m.Module == add.Module && m.Rva != 0
            && m.Attributes == (MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig)
            && m.Signature.Header.RawValue == 0 && m.Signature.ParameterTypes.Length == 0
            && m.Signature.ReturnType.IsVoid)
            ?? throw new NotSupportedException("CoreLib AppDomain.ProcessExit requires static void AppDomain.OnProcessExit()");
        ReachEntered(AppDomainProcessExit);
    }
}

internal sealed partial class CppEmitter
{
    internal bool HasProcessExit => _c.AppDomainProcessExit is not null;

    private void EmitProcessExit(CppOutput o)
    {
        // An Environment.Exit call site can be compiled before discovery of
        // the first subscription. Resolve the hook after the reach fixpoint.
        const string signature = "int32_t dn2cpp_notify_process_exit(int32_t code)";
        if (_c.AppDomainProcessExit is not { } callback)
        {
            o.Header.AppendLine($"inline {signature} {{ return code; }}");
            return;
        }
        o.Header.AppendLine(signature + ";");
        o.Data.AppendLine(signature);
        o.Data.AppendLine("{");
        o.Data.AppendLine("    dn2cpp_environment_exit_code().store(code, std::memory_order_relaxed);");
        o.Data.AppendLine($"    {callback.Emittable.CppName}();");
        o.Data.AppendLine("    return dn2cpp_environment_exit_code().load(std::memory_order_relaxed);");
        o.Data.AppendLine("}");
    }
}
