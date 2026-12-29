using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// The range helper constructs its diagnostic in ordinary IL; a sink that drops
// arguments loses ParamName, ActualValue and the enum-aware range message.
internal static class RangeThrowManagedBodyContract
{
    internal const string InvalidEnum = "ThrowArgumentException_InvalidEnumValue";
    internal const string Range = "ThrowArgumentOutOfRange_Range";

    internal static bool IsName(string? owner, string name) =>
        owner == "System.ThrowHelper" && name is Range or InvalidEnum;

    internal static bool IsSignature(string name, BlobReader blob)
    {
        if (blob.RemainingBytes < 4 || blob.ReadByte() != 0x10 || blob.ReadByte() != 1)
            return false;
        // CoreLib boxes the actual T and formats typeof(T).Name. The generic
        // parameter is unconstrained, including on the invalid-enum helper.
        if (name == InvalidEnum)
            return blob.RemainingBytes == 5 && blob.ReadByte() == 2 && blob.ReadByte() == 1
                && blob.ReadByte() == 0x1E && blob.ReadByte() == 0 && blob.ReadByte() == 0x0E;
        return name == Range && blob.RemainingBytes == 9
            && blob.ReadByte() == 4 && blob.ReadByte() == 1 && blob.ReadByte() == 0x0E
            && blob.ReadByte() == 0x1E && blob.ReadByte() == 0
            && blob.ReadByte() == 0x1E && blob.ReadByte() == 0
            && blob.ReadByte() == 0x1E && blob.ReadByte() == 0;
    }

    internal static bool IsDefinition(MetadataReader reader, MethodDefinitionHandle handle)
    {
        if (handle.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib"))
            return false;
        var method = reader.GetMethodDefinition(handle);
        var owner = reader.GetTypeDefinition(method.GetDeclaringType());
        var name = reader.GetString(method.Name);
        if (name is not (Range or InvalidEnum)
            || method.Attributes != (MethodAttributes.Assembly | MethodAttributes.Static | MethodAttributes.HideBySig)
            || method.ImplAttributes != MethodImplAttributes.IL || method.RelativeVirtualAddress == 0
            || !owner.GetDeclaringType().IsNil || owner.GetGenericParameters().Count != 0
            || !reader.StringComparer.Equals(owner.Namespace, "System") || !reader.StringComparer.Equals(owner.Name, "ThrowHelper")
            || (owner.Attributes & (TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Sealed))
                != (TypeAttributes.Abstract | TypeAttributes.Sealed)
            || method.GetGenericParameters().Count != 1 || !IsSignature(name, reader.GetBlobReader(method.Signature)))
            return false;
        foreach (var parameterHandle in method.GetGenericParameters())
        {
            var parameter = reader.GetGenericParameter(parameterHandle);
            if (parameter.Parent != handle || parameter.Index != 0
                || parameter.Attributes != GenericParameterAttributes.None || parameter.GetConstraints().Count != 0)
                return false;
        }
        return true;
    }
}
