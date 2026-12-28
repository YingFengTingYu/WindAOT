using System.Reflection;
using System.Reflection.Metadata;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

// Keep CoreLib's two-sided conversion protocol, including false plus default(out).
internal static class PrimitiveWideConversionContract
{
    internal static string? Owner(PrimitiveTypeCode source) => source switch
    {
        PrimitiveTypeCode.Byte => "System.Byte",
        PrimitiveTypeCode.SByte => "System.SByte",
        PrimitiveTypeCode.Char => "System.Char",
        PrimitiveTypeCode.Int16 => "System.Int16",
        PrimitiveTypeCode.UInt16 => "System.UInt16",
        PrimitiveTypeCode.Int32 => "System.Int32",
        PrimitiveTypeCode.UInt32 => "System.UInt32",
        PrimitiveTypeCode.Int64 => "System.Int64",
        PrimitiveTypeCode.UInt64 => "System.UInt64",
        PrimitiveTypeCode.IntPtr => "System.IntPtr",
        PrimitiveTypeCode.UIntPtr => "System.UIntPtr",
        PrimitiveTypeCode.Single => "System.Single",
        PrimitiveTypeCode.Double => "System.Double",
        _ => null,
    };

    internal static PrimitiveTypeCode Source(string owner) => owner switch
    {
        "System.Byte" => PrimitiveTypeCode.Byte,
        "System.SByte" => PrimitiveTypeCode.SByte,
        "System.Char" => PrimitiveTypeCode.Char,
        "System.Int16" => PrimitiveTypeCode.Int16,
        "System.UInt16" => PrimitiveTypeCode.UInt16,
        "System.Int32" => PrimitiveTypeCode.Int32,
        "System.UInt32" => PrimitiveTypeCode.UInt32,
        "System.Int64" => PrimitiveTypeCode.Int64,
        "System.UInt64" => PrimitiveTypeCode.UInt64,
        "System.IntPtr" => PrimitiveTypeCode.IntPtr,
        "System.UIntPtr" => PrimitiveTypeCode.UIntPtr,
        "System.Single" => PrimitiveTypeCode.Single,
        "System.Double" => PrimitiveTypeCode.Double,
        _ => PrimitiveTypeCode.Void,
    };

    internal static bool IsSlot(string name) => name is
        "TryConvertToChecked" or "TryConvertToSaturating" or "TryConvertToTruncating"
        or "TryConvertFromChecked" or "TryConvertFromSaturating" or "TryConvertFromTruncating";

    internal static bool From(string name) => name.Contains("TryConvertFrom", StringComparison.Ordinal);

    internal static string BodyName(string owner, string slot)
    {
        string self = owner switch { "System.IntPtr" => "nint", "System.UIntPtr" => "nuint", _ => owner };
        return $"System.Numerics.INumberBase<{self}>.{slot}";
    }

    internal static bool IsBodyName(string owner, string name)
    {
        if (owner != "System.Decimal" && Source(owner) == PrimitiveTypeCode.Void) return false;
        if (name is "TryConvertFrom" or "TryConvertTo" || IsSlot(name)) return true;
        if (!name.StartsWith("System.Numerics.INumberBase<", StringComparison.Ordinal)) return false;
        string slot = name.Substring(name.LastIndexOf('.') + 1);
        return IsSlot(slot) && name == BodyName(owner, slot);
    }

    internal static bool IsSignature(BlobReader blob, PrimitiveTypeCode source, bool from, TypeDefinitionHandle decimalType = default)
    {
        if (!Byte(ref blob, 0x10) || !Byte(ref blob, 1) || !Byte(ref blob, 2) || !Byte(ref blob, 2)) return false;
        return Operand(ref blob, source, from, decimalType) && Byte(ref blob, 0x10)
            && Operand(ref blob, source, !from, decimalType) && blob.RemainingBytes == 0;
    }

    private static bool Operand(ref BlobReader blob, PrimitiveTypeCode source, bool other, TypeDefinitionHandle decimalType) =>
        other ? Byte(ref blob, 0x1e) && Byte(ref blob, 0)
        : !decimalType.IsNil ? TypeToken(ref blob, 0x11, decimalType)
        : source == PrimitiveTypeCode.Void ? Byte(ref blob, 0x13) && Byte(ref blob, 0)
        : Byte(ref blob, (byte)source);

    private static bool TypeToken(ref BlobReader blob, byte kind, TypeDefinitionHandle type) =>
        Byte(ref blob, kind) && blob.TryReadCompressedInteger(out int token)
        && token == (SRME.GetRowNumber(type) << 2);

    internal static bool DecimalParent(MetadataReader reader, EntityHandle parent, TypeDefinitionHandle contract,
        TypeDefinitionHandle self)
    {
        if (parent.Kind != HandleKind.TypeSpecification) return false;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)parent).Signature);
        return Byte(ref blob, 0x15) && TypeToken(ref blob, 0x12, contract)
            && Byte(ref blob, 1) && TypeToken(ref blob, 0x11, self) && blob.RemainingBytes == 0;
    }

    internal static bool HasConstraint(MetadataReader reader, MethodDefinition method)
    {
        var parameters = method.GetGenericParameters();
        if (parameters.Count != 1) return false;
        var parameter = reader.GetGenericParameter(parameters.First());
        var constraints = parameter.GetConstraints();
        if (parameter.Index != 0 || parameter.Attributes != GenericParameterAttributes.None || constraints.Count != 1) return false;
        var constraint = reader.GetGenericParameterConstraint(constraints.First()).Type;
        if (constraint.Kind != HandleKind.TypeSpecification) return false;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)constraint).Signature);
        return Byte(ref blob, 0x15) && Byte(ref blob, 0x12)
            && blob.TryReadCompressedInteger(out int coded) && (coded & 3) == 0 && coded >> 2 != 0
            && coded >> 2 <= reader.TypeDefinitions.Count
            && BinaryIntegerEndianContract.IsNamedType(reader, SRME.TypeDefinitionHandle(coded >> 2), "System.Numerics", "INumberBase`1")
            && Byte(ref blob, 1) && Byte(ref blob, 0x1e) && Byte(ref blob, 0) && blob.RemainingBytes == 0;
    }

    internal static bool IsBodyDefinition(MetadataReader reader, MethodDefinitionHandle handle, string owner, string name)
    {
        if (!IsBodyName(owner, name) || handle.IsNil || !reader.IsAssembly
            || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, "System.Private.CoreLib")) return false;
        var method = reader.GetMethodDefinition(handle);
        var type = reader.GetTypeDefinition(method.GetDeclaringType());
        return BinaryIntegerEndianContract.IsNamedType(reader, method.GetDeclaringType(), "System", owner.Substring(7))
            && type.GetGenericParameters().Count == 0
            && (type.Attributes & (TypeAttributes.Interface | TypeAttributes.Abstract | TypeAttributes.Sealed)) == TypeAttributes.Sealed
            && type.BaseType.Kind == HandleKind.TypeDefinition
            && BinaryIntegerEndianContract.IsNamedType(reader, (TypeDefinitionHandle)type.BaseType, "System", "ValueType")
            && reader.StringComparer.Equals(method.Name, name)
            && method.Attributes == (MethodAttributes.Private | MethodAttributes.Static | MethodAttributes.HideBySig)
            && method.ImplAttributes == MethodImplAttributes.AggressiveInlining && method.RelativeVirtualAddress != 0
            && HasConstraint(reader, method) && IsSignature(reader.GetBlobReader(method.Signature), Source(owner), From(name),
                owner == "System.Decimal" ? method.GetDeclaringType() : default);
    }

    private static bool Byte(ref BlobReader blob, byte value) => blob.RemainingBytes != 0 && blob.ReadByte() == value;
}
