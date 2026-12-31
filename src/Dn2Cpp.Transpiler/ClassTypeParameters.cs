using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

/// <summary>Which class type parameters a metadata token's instantiation mentions, read
/// off its blobs alone: one bit per parameter index, the last bit standing for every
/// index past it. A member reference answers its declaring type's, a method
/// specification its declaring type's and its method arguments', and a stand-alone
/// signature its return and parameter types'.</summary>
internal static class ClassTypeParameters
{
    // GVM dispatch keeps the actual slot signature. A method argument
    // occurring anywhere in it, including behind a byref or a function
    // pointer, cannot be erased independently of that slot.
    internal static ulong MethodSignatureArguments(MetadataReader reader, MethodDefinitionHandle handle)
    {
        var signature = reader.GetMethodDefinition(handle).DecodeSignature(Mask.Method, null);
        return Mask.Method.GetFunctionPointerType(signature);
    }

    internal static bool UsesOwnerInSignature(MetadataReader reader, MethodDefinitionHandle handle,
        StandaloneSignatureHandle locals)
    {
        var signature = reader.GetMethodDefinition(handle).DecodeSignature(Mask.Instance, null);
        if (Mask.Instance.GetFunctionPointerType(signature) != 0) return true;
        if (!locals.IsNil)
            foreach (ulong mask in reader.GetStandaloneSignature(locals).DecodeLocalSignature(Mask.Instance, null))
                if (mask != 0) return true;
        return false;
    }

    internal static ulong Of(MetadataReader reader, EntityHandle token)
    {
        switch (token.Kind)
        {
            case HandleKind.TypeSpecification:
                return reader.GetTypeSpecification((TypeSpecificationHandle)token).DecodeSignature(Mask.Instance, null);
            case HandleKind.MemberReference:
                var parent = reader.GetMemberReference((MemberReferenceHandle)token).Parent;
                return parent.Kind == HandleKind.TypeSpecification ? Of(reader, parent) : 0;
            case HandleKind.MethodSpecification:
                var spec = reader.GetMethodSpecification((MethodSpecificationHandle)token);
                ulong mask = Of(reader, spec.Method);
                foreach (ulong arg in spec.DecodeSignature(Mask.Instance, null))
                    mask |= arg;
                return mask;
            case HandleKind.StandaloneSignature:
                var signature = reader.GetStandaloneSignature((StandaloneSignatureHandle)token)
                    .DecodeMethodSignature(Mask.Instance, null);
                return Mask.Instance.GetFunctionPointerType(signature);
            default:
                return 0;
        }
    }

    /// <summary>Whether a type token is a class type parameter itself.</summary>
    internal static bool IsBare(MetadataReader reader, EntityHandle type) => BareIndex(reader, type) is not null;

    /// <summary>The index of the class type parameter a type token is itself, or null.</summary>
    internal static int? BareIndex(MetadataReader reader, EntityHandle type)
    {
        if (type.Kind != HandleKind.TypeSpecification)
            return null;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
        return blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeParameter
            ? blob.ReadCompressedInteger()
            : null;
    }

    /// <summary>Whether a type token is an instantiation of a generic value type, which
    /// its blob states whatever the arguments.</summary>
    internal static bool IsValueTypeInstance(MetadataReader reader, EntityHandle type)
    {
        if (type.Kind != HandleKind.TypeSpecification)
            return false;
        var blob = reader.GetBlobReader(reader.GetTypeSpecification((TypeSpecificationHandle)type).Signature);
        return blob.ReadSignatureTypeCode() == SignatureTypeCode.GenericTypeInstance
            && blob.ReadByte() == (byte)SignatureTypeKind.ValueType;
    }

    // Reuse the metadata-only decoder. A declaration can expose a Type
    // through a reflected signature, an enclosing type, BaseType, or a
    // generic instantiation even without an explicit typeof in reachable IL.
    internal static HashSet<TypeDefinitionHandle> SignatureDefinitions(MetadataReader reader)
    {
        var found = new HashSet<TypeDefinitionHandle>();
        var probe = new Mask(definitions: found);
        void Include(EntityHandle type)
        {
            if (!type.IsNil && type.Kind == HandleKind.TypeDefinition)
                found.Add((TypeDefinitionHandle)type);
        }
        foreach (var h in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(h);
            Include(type.GetDeclaringType());
            Include(type.BaseType);
        }
        foreach (var h in reader.FieldDefinitions)
            reader.GetFieldDefinition(h).DecodeSignature(probe, null);
        foreach (var h in reader.MethodDefinitions)
            reader.GetMethodDefinition(h).DecodeSignature(probe, null);
        foreach (var h in reader.PropertyDefinitions)
            reader.GetPropertyDefinition(h).DecodeSignature(probe, null);
        foreach (var h in reader.EventDefinitions)
            Include(reader.GetEventDefinition(h).Type);
        for (int i = reader.GetTableRowCount(TableIndex.GenericParamConstraint); i > 0; --i)
            Include(reader.GetGenericParameterConstraint(SRME.GenericParameterConstraintHandle(i)).Type);
        for (int i = reader.GetTableRowCount(TableIndex.TypeSpec); i > 0; --i)
            reader.GetTypeSpecification(SRME.TypeSpecificationHandle(i)).DecodeSignature(probe, null);
        for (int i = reader.GetTableRowCount(TableIndex.MethodSpec); i > 0; --i)
            reader.GetMethodSpecification(SRME.MethodSpecificationHandle(i)).DecodeSignature(probe, null);
        return found;
    }

    private sealed class Mask(bool method = false, HashSet<TypeDefinitionHandle>? definitions = null)
        : ISignatureTypeProvider<ulong, object?>
    {
        internal static readonly Mask Instance = new();
        internal static readonly Mask Method = new(true);

        public ulong GetArrayType(ulong elementType, ArrayShape shape) => elementType;
        public ulong GetByReferenceType(ulong elementType) => elementType;
        public ulong GetFunctionPointerType(MethodSignature<ulong> signature)
        {
            ulong mask = signature.ReturnType;
            foreach (ulong p in signature.ParameterTypes)
                mask |= p;
            return mask;
        }
        public ulong GetGenericInstantiation(ulong genericType, ImmutableArray<ulong> typeArguments)
        {
            ulong mask = genericType;
            foreach (ulong a in typeArguments)
                mask |= a;
            return mask;
        }
        public ulong GetGenericMethodParameter(object? genericContext, int index) => method ? 1UL << Math.Min(index, 63) : 0;
        public ulong GetGenericTypeParameter(object? genericContext, int index) => method ? 0 : 1UL << Math.Min(index, 63);
        public ulong GetModifiedType(ulong modifier, ulong unmodifiedType, bool isRequired) => unmodifiedType;
        public ulong GetPinnedType(ulong elementType) => elementType;
        public ulong GetPointerType(ulong elementType) => elementType;
        public ulong GetPrimitiveType(PrimitiveTypeCode typeCode) => 0;
        public ulong GetSZArrayType(ulong elementType) => elementType;
        public ulong GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind)
        {
            definitions?.Add(handle);
            return 0;
        }
        public ulong GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => 0;
        public ulong GetTypeFromSpecification(MetadataReader reader, object? genericContext,
            TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);
    }
}
