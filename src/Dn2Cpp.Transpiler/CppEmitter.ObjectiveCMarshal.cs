namespace Dn2Cpp;

internal sealed partial class CppEmitter
{
    private bool _objectiveCExceptionHandler;

    // The public Initialize method stores the propagation delegate in a GC
    // root in CoreLib. Reuse the ordinary delegate invoker. NativeAOT supplies
    // a default RuntimeMethodHandle here, as the calling IL frame has unwound.
    private void EmitObjectiveCExceptionHandler(CppOutput output)
    {
        var owner = EmittedClasses.FirstOrDefault(c => c.Module.IsTargetFramework &&
            c.Module.AssemblyName == "System.Private.CoreLib" &&
            c.FullName == "System.Runtime.InteropServices.ObjectiveC.ObjectiveCMarshal");
        var field = owner?.Fields.FirstOrDefault(f => f.IsStatic && f.Name == "s_unhandledExceptionPropagationHandler");
        if (field?.Type.Class is not { IsDelegate: true } handler || !_delegateInvokerClasses.Contains(handler) ||
            !owner!.Methods.Any(m => m.Name == "Initialize" && _c.Reachable.Contains(m)))
        {
            output.Header.AppendLine("inline void dn2cpp_objc_propagate(Dn2CppObject*) {}");
            return;
        }
        _objectiveCExceptionHandler = true;
        output.Header.AppendLine("void dn2cpp_objc_propagate(Dn2CppObject*);");
        output.Data.AppendLine($$"""
            void dn2cpp_objc_propagate(Dn2CppObject* exception)
            {
                auto* delegate = __atomic_load_n(&{{field.CppStaticName}}, __ATOMIC_ACQUIRE);
                if (!delegate) return;
                intptr_t context = 0;
                void* callback = dginvoke_{{handler.CppName}}(delegate, exception, {}, &context);
                if (!callback) return;
                reinterpret_cast<void (*)(intptr_t)>(callback)(context);
                dn2cpp_fail("The Objective-C exception propagation callback returned.");
            }
            """);
    }
}
