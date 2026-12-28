using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal sealed partial class MethodCompiler
{
    // LightLambda.MakeDelegate supplies Func<object[], object>. The desktop
    // framework calls an UnsafeAccessor targeting NativeAOT-only CoreLib code.
    // Keep the framework interpreter and supply just its typed delegate bridge.
    private bool TryEmitExpressionDelegate(MethodInfo callee)
    {
        if (_method.Name != "CreateObjectArrayDelegate"
            || _method.DeclaringClass != callee.DeclaringClass
            || callee.DeclaringClass.FullName != "System.Dynamic.Utils.DelegateHelpers"
            || callee.Module.AssemblyName != "System.Linq.Expressions"
            || callee.Module != callee.DeclaringClass.Module || callee.IsSynthetic || callee.Handle.IsNil
            || callee.Attributes != (MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig)
            || callee.ImplAttributes != MethodImplAttributes.NoInlining || callee.PInvoke is not null
            || !callee.Name.StartsWith("<CreateObjectArrayDelegate>g__CreateObjectArrayDelegate|", StringComparison.Ordinal))
            return false;
        var reader = callee.Module.Reader;
        var definition = reader.GetMethodDefinition(callee.Handle);
        var sig = definition.DecodeSignature(RawSignatureProvider.Instance, null);
        if (sig.Header.RawValue != 0 || sig.GenericParameterCount != 0 || sig.ReturnType != "System.Delegate"
            || sig.ParameterTypes is not ["System.Object", "System.Type", "System.Func`2<System.Object[],System.Object>"]
            || !IsObjectArrayAccessor(reader, definition))
            return false;
        Comp.NoteReceiverlessDelegateBind();
        Comp.NeedsDelegateInvokeRows = true;
        var handler = Pop();
        var delegateType = Pop();
        Pop(); // Static UnsafeAccessor owner, always null on this framework path.
        Push(StackKind.Ref, "Dn2CppObject*",
            $"dn2cpp_delegate_create_object_array({Cast(delegateType, "Dn2CppType*")}, {Cast(handler, "Dn2CppObject*")})");
        return true;
    }

    private static bool IsObjectArrayAccessor(MetadataReader reader, MethodDefinition method)
    {
        const string expected = "Internal.Runtime.Augments.DynamicDelegateAugments, System.Private.CoreLib";
        const string ns = "System.Runtime.CompilerServices.";
        bool target = false;
        foreach (var h in method.GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(h);
            if (PreservationReader.AttributeTypeName(reader, attribute) != ns + "UnsafeAccessorAttribute")
                continue;
            var value = reader.GetBlobReader(attribute.Value);
            if (target || value.ReadUInt16() != 1 || value.ReadInt32() != 2 // StaticMethod
                || value.ReadUInt16() != 1 || value.ReadByte() != 0x54 || value.ReadByte() != 0x0e
                || value.ReadSerializedString() != "Name" || value.ReadSerializedString() != "CreateObjectArrayDelegate"
                || value.RemainingBytes != 0)
                return false;
            target = true;
        }
        bool owner = false;
        foreach (var ph in method.GetParameters())
        {
            var param = reader.GetParameter(ph);
            foreach (var ah in param.GetCustomAttributes())
            {
                var attribute = reader.GetCustomAttribute(ah);
                if (PreservationReader.AttributeTypeName(reader, attribute) != ns + "UnsafeAccessorTypeAttribute")
                    continue;
                var value = reader.GetBlobReader(attribute.Value);
                if (owner || param.SequenceNumber != 1 || value.ReadUInt16() != 1
                    || value.ReadSerializedString() != expected || value.ReadUInt16() != 0 || value.RemainingBytes != 0)
                    return false;
                owner = true;
            }
        }
        return target && owner;
    }
}
