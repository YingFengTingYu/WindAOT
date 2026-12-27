using System.Reflection.Metadata;
using System.Runtime.CompilerServices;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    private const string GuardName = "ThrowIfDeserializationInProgress";

    internal static bool IsProcessSerializationGuardAccessor(MethodInfo method)
    {
        if (method.Rva != 0 || method.PInvoke is not null || !method.IsStatic || method.Handle.IsNil
            || method.Module.AssemblyName != "System.Diagnostics.Process"
            || method.DeclaringClass.FullName != "System.Runtime.Serialization.SerializationGuard"
            || method.Signature.Header.RawValue != 0 || !method.Signature.ReturnType.IsVoid
            || method.Signature.ParameterTypes is not
                [{ Class.FullName: "System.Runtime.Serialization.SerializationInfo" },
                    { Primitive: PrimitiveTypeCode.String }, { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.Int32 }])
            return false;

        // The local function's generated name is not a binding contract.
        // The StaticMethod attribute names the target on the marker type.
        var reader = method.Module.Reader;
        foreach (var handle in reader.GetMethodDefinition(method.Handle).GetCustomAttributes())
        {
            var attribute = reader.GetCustomAttribute(handle);
            if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
            var ctor = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor);
            if (ctor.Parent.Kind != HandleKind.TypeReference || !reader.StringComparer.Equals(ctor.Name, ".ctor")) continue;
            var type = reader.GetTypeReference((TypeReferenceHandle)ctor.Parent);
            if (!reader.StringComparer.Equals(type.Namespace, "System.Runtime.CompilerServices")
                || !reader.StringComparer.Equals(type.Name, "UnsafeAccessorAttribute")) continue;
            var blob = reader.GetBlobReader(attribute.Value);
            return blob.ReadUInt16() == 1 && blob.ReadInt32() == (int)UnsafeAccessorKind.StaticMethod
                && blob.ReadUInt16() == 1 && blob.ReadByte() == 0x54 && blob.ReadByte() == (byte)SignatureTypeCode.String
                && blob.ReadSerializedString() == "Name" && blob.ReadSerializedString() == GuardName
                && blob.RemainingBytes == 0;
        }
        return false;
    }

    internal static bool IsSerializationGuardTarget(MethodInfo method) =>
        method.Module.AssemblyName == "System.Private.CoreLib" && method.Signature.Header.RawValue == 0
        && method.Signature.ReturnType.IsVoid && method.Signature.ParameterTypes is
            [{ Primitive: PrimitiveTypeCode.String }, { Kind: TypeKind.ByRef, Element.Primitive: PrimitiveTypeCode.Int32 }];
}
