using System.Collections.Immutable;
using System.Reflection.Metadata;

// Keep the source and generated signatures separate. The native signature
// can include extra parameters, fixed buffers and converted return types.
sealed class TypeNames : ISignatureTypeProvider<string, object?>, ICustomAttributeTypeProvider<string>
{
    public static string Type(MetadataReader reader, EntityHandle handle) => handle.Kind switch
    {
        HandleKind.TypeDefinition => Definition(reader, reader.GetTypeDefinition((TypeDefinitionHandle)handle)),
        HandleKind.TypeReference => Reference(reader, reader.GetTypeReference((TypeReferenceHandle)handle)),
        HandleKind.TypeSpecification => reader.GetTypeSpecification((TypeSpecificationHandle)handle)
            .DecodeSignature(new TypeNames(), null),
        _ => handle.Kind.ToString()
    };

    private static string Definition(MetadataReader reader, TypeDefinition type)
    {
        string name = reader.GetString(type.Name);
        if (type.IsNested) return Type(reader, type.GetDeclaringType()) + "+" + name;
        return type.Namespace.IsNil ? name : reader.GetString(type.Namespace) + "." + name;
    }

    private static string Reference(MetadataReader reader, TypeReference type)
    {
        string name = reader.GetString(type.Name);
        if (type.ResolutionScope.Kind == HandleKind.TypeReference)
            return Type(reader, type.ResolutionScope) + "+" + name;
        return type.Namespace.IsNil ? name : reader.GetString(type.Namespace) + "." + name;
    }

    public static string Signature(MethodSignature<string> signature) =>
        signature.ReturnType + "(" + string.Join(',', signature.ParameterTypes) + ")";

    public string GetArrayType(string type, ArrayShape shape) => type + "[" + new string(',', shape.Rank - 1) + "]";
    public string GetByReferenceType(string type) => type + "&";
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fn*" + Signature(signature);
    public string GetGenericInstantiation(string type, ImmutableArray<string> arguments) =>
        type + "<" + string.Join(',', arguments) + ">";
    public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? context, int index) => "!" + index;
    public string GetModifiedType(string modifier, string type, bool required) => type;
    public string GetPinnedType(string type) => type;
    public string GetPointerType(string type) => type + "*";
    public string GetPrimitiveType(PrimitiveTypeCode code) => code.ToString();
    public string GetSZArrayType(string type) => type + "[]";
    public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte kind) => Type(reader, handle);
    public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte kind) => Type(reader, handle);
    public string GetTypeFromSpecification(MetadataReader reader, object? context, TypeSpecificationHandle handle, byte kind) =>
        Type(reader, handle);
    public string GetSystemType() => "System.Type";
    public bool IsSystemType(string type) => type == GetSystemType();
    public string GetTypeFromSerializedName(string name) => name;
    // The only decoded attributes are LibraryImport (StringMarshalling) and OS names.
    public PrimitiveTypeCode GetUnderlyingEnumType(string type) =>
        type.Split(',')[0] == "System.Runtime.InteropServices.StringMarshalling"
        ? PrimitiveTypeCode.Int32 : throw new InvalidDataException(type);
}
