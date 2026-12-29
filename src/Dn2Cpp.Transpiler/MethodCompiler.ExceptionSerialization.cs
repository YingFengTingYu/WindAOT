using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    private static bool IsExceptionSerializationSignature(MethodSignature<TypeDesc> sig) =>
        sig.Header.RawValue == 0x20 && sig.ReturnType.IsVoid && sig.ParameterTypes is
        [{ Class.FullName: "System.Runtime.Serialization.SerializationInfo" },
         { Class.FullName: "System.Runtime.Serialization.StreamingContext" }];

    private bool InExceptionSerialization => _method.Module.AssemblyName == "System.Private.CoreLib"
        && _method.DeclaringClass.FullName == "System.Exception"
        && _method.Name is ".ctor" or "GetObjectData"
        && IsExceptionSerializationSignature(_method.Signature);

    private bool TryEmitExceptionSerialization(string name, MethodSignature<TypeDesc> sig)
    {
        // Use the real constructor and writer only at a call site. Reaching
        // Exception's vtable alone must not activate serialization.
        if (name is (".ctor" or "GetObjectData") && IsExceptionSerializationSignature(sig))
        {
            var body = Comp.ReachIntrinsicMethod("System.Exception", name,
                static m => m.Module.AssemblyName == "System.Private.CoreLib"
                    && IsExceptionSerializationSignature(m.Signature), virtualDispatch: CallIsVirtual);
            string context = Cast(Pop(), CppTypes.Of(sig.ParameterTypes[1]));
            string info = Cast(Pop(), CppTypes.Of(sig.ParameterTypes[0]));
            string receiver = Cast(Pop(), ReceiverCppType(body.DeclaringClass));
            if (CallIsVirtual) Emit($"dn2cpp_null_check({receiver});");
            List<string> args = [receiver, info, context];
            string call = DirectCall(body, args);
            if (CallIsVirtual && body.IsVirtual)
            {
                // Runtime-created exception objects can lack a managed vtable.
                string type = $"((Dn2CppObject*){receiver})->type";
                call = $"({type}->vtable == nullptr ? {call} : {SlotDispatchCall(body, args)})";
            }
            EmitCallResult(body, call);
            return true;
        }

        if (!InExceptionSerialization || !sig.Header.IsInstance) return false;
        switch (name)
        {
            case "GetClassName" when sig.ParameterTypes.Length == 0 && sig.ReturnType.IsString:
            {
                var body = Comp.ReachIntrinsicMethod("System.Exception", name,
                    static m => !m.IsStatic && m.Signature.ParameterTypes.Length == 0 && m.Signature.ReturnType.IsString);
                EmitCallResult(body, DirectCall(body, [Cast(Pop(), ReceiverCppType(body.DeclaringClass))]));
                return true;
            }
            case "get_SerializationStackTraceString" when sig.ParameterTypes.Length == 0 && sig.ReturnType.IsString:
                Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_exception_serialization_trace({Cast(Pop(), "Dn2CppExceptionObject*")}, false)");
                return true;
            // NativeAOT has no CoreCLR Watson data or AppDomain remoting.
            // The getter returns null and the partial restore method is absent.
            case "get_SerializationWatsonBuckets" when sig.ParameterTypes.Length == 0
                && sig.ReturnType.IsObject:
                Pop();
                Push(StackKind.Ref, CppTypes.Of(sig.ReturnType), "nullptr");
                return true;
            case "RestoreRemoteStackTrace" when IsExceptionSerializationSignature(sig):
                Pop(); Pop(); Pop();
                return true;
            default:
                return false;
        }
    }

    private bool TryLoadSerializedExceptionField(FieldInfo fld, StackEntry obj)
    {
        if (!InExceptionSerialization) return false;
        string receiver = Cast(obj, "Dn2CppExceptionObject*");
        switch (fld.Name)
        {
            case "_HResult" when fld.Type.Primitive == PrimitiveTypeCode.Int32:
                Push(StackKind.I4, "int32_t", $"{receiver}->hresult");
                return true;
            case "_data" when fld.Type.Class?.FullName == "System.Collections.IDictionary":
                Push(StackKind.Ref, "Dn2CppObject*", $"{receiver}->data");
                return true;
            case "_remoteStackTraceString" when fld.Type.IsString:
                Push(StackKind.Ref, "Dn2CppString*", $"dn2cpp_exception_serialization_trace({receiver}, true)");
                return true;
            default:
                return false;
        }
    }

    private bool TryStoreSerializedExceptionField(FieldInfo fld, StackEntry obj, StackEntry value)
    {
        if (!InExceptionSerialization) return false;
        string receiver = Cast(obj, "Dn2CppExceptionObject*");
        switch (fld.Name)
        {
            case "_xcode" when fld.Type.Primitive == PrimitiveTypeCode.Int32:
                // CoreCLR's native exception code initializer has no NativeAOT slot.
                return true;
            case "_HResult" when fld.Type.Primitive == PrimitiveTypeCode.Int32:
                Emit($"{receiver}->hresult = {Cast(value, "int32_t")};");
                return true;
            case "_data" when fld.Type.Class?.FullName == "System.Collections.IDictionary":
                Emit($"dn2cpp_gc_store_ref(&{receiver}->data, {Cast(value, "Dn2CppObject*")});");
                return true;
            case "_stackTraceString" or "_remoteStackTraceString" when fld.Type.IsString:
                string remote = fld.Name == "_remoteStackTraceString" ? "true" : "false";
                Emit($"dn2cpp_exception_restore_trace({receiver}, {Cast(value, "Dn2CppString*")}, {remote});");
                return true;
            default:
                return false;
        }
    }
}
