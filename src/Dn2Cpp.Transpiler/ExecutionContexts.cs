using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class Compilation
{
    internal sealed record ExecutionContextMethods(MethodInfo Capture, MethodInfo Restore);
    internal ExecutionContextMethods? ExecutionContextCallbacks { get; private set; }

    // The native scheduler crosses the boundary between two invocations of
    // managed code. The local value map, suppression and change notifications
    // remain entirely within CoreLib.
    private void NoteExecutionContextUse(MethodInfo method)
    {
        if (method.Name is "set_CurrentCulture" or "set_CurrentUICulture"
            && method.DeclaringClass is { FullName: "System.Globalization.CultureInfo",
                Module.AssemblyName: "System.Private.CoreLib" } culture)
        {
            string fieldName = method.Name == "set_CurrentCulture" ? "s_asyncLocalCurrentCulture" : "s_asyncLocalCurrentUICulture";
            var field = culture.EnsureMembers().Fields.Single(f => f.Name == fieldName && f.IsStatic
                && f.Type.Class?.Context.TypeArgs is [var value] && value.Class == culture);
            if (IntrinsicManagedStaticFields.Add(field)) NoteReferencedType(field.Type.Class!);
        }
        if (ExecutionContextCallbacks is not null || method.DeclaringClass is not
            { FullName: "System.Threading.ExecutionContext", Module.AssemblyName: "System.Private.CoreLib" } owner)
            return;
        var members = owner.EnsureMembers().Methods;
        var capture = members.SingleOrDefault(m => m.Name == "Capture" && m.IsStatic && m.Rva != 0
            && m.Signature.ParameterTypes.Length == 0 && m.Signature.ReturnType.Class == owner);
        var restore = members.SingleOrDefault(m => m.Name == "RestoreInternal" && m.IsStatic && m.Rva != 0
            && m.Signature.ReturnType.IsVoid && m.Signature.ParameterTypes is [var context] && context.Class == owner);
        if (capture is null || restore is null)
            throw new NotSupportedException("Execution context flow requires CoreLib Capture and RestoreInternal");
        ExecutionContextCallbacks = new(capture, restore);
        if (method != capture) Reach(capture);
        if (method != restore) Reach(restore);
    }
}

internal sealed partial class MethodCompiler
{
    // The two CoreLib AsyncLocal notifications update thread-static fast paths
    // used by both managed getters and native number formatting.
    private bool TryStoreThreadCulture(FieldInfo field)
    {
        if (field.Name is not ("s_currentThreadCulture" or "s_currentThreadUICulture")
            || field.DeclaringClass != Method.DeclaringClass || !field.IsThreadStatic
            || field.Type.Class != field.DeclaringClass || !CoreIntrinsics.IsManagedPlatformBody(Method))
            return false;
        bool ui = field.Name == "s_currentThreadUICulture";
        if (Method.Name != (ui ? "AsyncLocalSetCurrentUICulture" : "AsyncLocalSetCurrentCulture"))
            throw new NotSupportedException("Unexpected write to a thread culture slot");
        Emit($"dn2cpp_thread_install_culture({Cast(Pop(), "const Dn2CppNumberFormatInfo*")}, {(ui ? "true" : "false")});");
        return true;
    }

    private bool TryThreadContextField(FieldInfo field, ILOpCode op)
    {
        if (TryThreadWaitStorage(field, op)) return true;
        if (field.Name is not ("_executionContext" or "_synchronizationContext")
            || field.DeclaringClass is not { FullName: "System.Threading.Thread", Module.AssemblyName: "System.Private.CoreLib" })
            return false;
        bool execution = field.Name == "_executionContext";
        string expected = execution ? "System.Threading.ExecutionContext" : "System.Threading.SynchronizationContext";
        if (field.IsStatic || field.IsThreadStatic || field.Type.Class is not { } type
            || type.Module != field.DeclaringClass.Module || type.FullName != expected || op == ILOpCode.Ldflda)
            throw new NotSupportedException($"Unsupported CoreLib thread context field access: {field.Name} {op}");
        var value = op == ILOpCode.Stfld ? Pop() : null;
        string thread = Cast(Pop(), "Dn2CppThread*");
        if (!execution)
            Emit($"dn2cpp_require_current_thread({thread});");
        if (value is not null)
        {
            if (execution)
                Emit($"dn2cpp_thread_set_execution_context({thread}, {Cast(value, "Dn2CppObject*")});");
            else
                EmitSyncContextSet(value, field.Type);
            return true;
        }
        string cpp = CppTypes.Of(field.Type);
        string read = execution ? $"dn2cpp_thread_execution_context({thread})" : "dn2cpp_sync_ctx_get()";
        _c.NoteReferencedType(type);
        Push(StackKind.Ref, cpp, $"({cpp}){read}", field.Type);
        return true;
    }
}

internal sealed partial class CppEmitter
{
    private void EmitExecutionContextCallbacks(CppOutput output)
    {
        if (_c.ExecutionContextCallbacks is not { } hooks) return;
        var type = CppTypes.Of(hooks.Capture.Signature.ReturnType);
        output.Header.AppendLine("extern const Dn2CppExecutionContextCallbacks dn2cpp_image_execution_context;");
        var text = output.Data;
        text.AppendLine("static Dn2CppObject* dn2cpp_image_capture_execution_context() {");
        text.AppendLine($"    return (Dn2CppObject*){hooks.Capture.Emittable.CppName}();");
        text.AppendLine("}");
        text.AppendLine("static void dn2cpp_image_restore_execution_context(Dn2CppObject* value) {");
        text.AppendLine($"    {hooks.Restore.Emittable.CppName}(({type})value);");
        text.AppendLine("}");
        text.AppendLine("extern const Dn2CppExecutionContextCallbacks dn2cpp_image_execution_context = {");
        text.AppendLine("    &dn2cpp_image_capture_execution_context, &dn2cpp_image_restore_execution_context };");
    }
}
