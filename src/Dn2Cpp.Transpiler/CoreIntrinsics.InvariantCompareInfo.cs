using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool IsInvariantCompareInfoInitializer(MethodInfo method)
    {
        var cls = method.DeclaringClass;
        if (method.Name is not (".ctor" or "InitSort") || !IsInvariantCompareInfoType(cls)
            || method.Module != cls.Module || method.Handle.IsNil || method.IsSynthetic || method.Rva == 0
            || method.ImplAttributes != MethodImplAttributes.IL || method.PInvoke is not null
            || cls.Context.MethodArgs.Length != 0
            || method.Context.TypeArgs.Length != 0 || method.Context.MethodArgs.Length != 0)
            return false;
        var expected = method.Name == ".ctor"
            ? MethodAttributes.Assembly | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName
            : MethodAttributes.Private | MethodAttributes.HideBySig;
        var reader = method.Module.Reader;
        var definition = reader.GetMethodDefinition(method.Handle);
        if (method.Attributes != expected || definition.GetDeclaringType() != cls.Handle
            || definition.Attributes != method.Attributes || definition.ImplAttributes != method.ImplAttributes
            || definition.RelativeVirtualAddress != method.Rva
            || !reader.StringComparer.Equals(definition.Name, method.Name)
            || definition.GetGenericParameters().Count != 0)
            return false;
        var blob = reader.GetBlobReader(definition.Signature);
        if (blob.RemainingBytes < 5 || blob.ReadByte() != 0x20 || blob.ReadByte() != 1
            || blob.ReadByte() != 1 || blob.ReadByte() != 0x12
            || !blob.TryReadCompressedInteger(out int token) || (token & 3) != 0
            || (token >> 2) == 0 || (token >> 2) > reader.TypeDefinitions.Count || blob.RemainingBytes != 0)
            return false;
        var cultureHandle = System.Reflection.Metadata.Ecma335.MetadataTokens.TypeDefinitionHandle(token >> 2);
        var parameter = reader.GetTypeDefinition(cultureHandle);
        if (!parameter.GetDeclaringType().IsNil || parameter.GetGenericParameters().Count != 0
            || (parameter.Attributes & TypeAttributes.Interface) != 0
            || !reader.StringComparer.Equals(parameter.Namespace, "System.Globalization")
            || !reader.StringComparer.Equals(parameter.Name, "CultureInfo")
            || !TryGetInvariantCompareInfoInitializerFields(cls, out _, out _, out _))
            return false;
        if (!method.SignatureReady) return true;
        var signature = method.Signature;
        return signature.Header.RawValue == 0x20 && signature.GenericParameterCount == 0
            && signature.RequiredParameterCount == 1 && signature.ReturnType.IsVoid
            && signature.ParameterTypes is [{ Kind: TypeKind.Class, Class: { } culture }]
            && culture.Module == method.Module && culture.FullName == "System.Globalization.CultureInfo"
            && culture.Handle == cultureHandle && !culture.IsValueType && !culture.IsInterface
            && culture.GenericArity == 0 && culture.Context.TypeArgs.Length == 0 && culture.Context.MethodArgs.Length == 0;
    }

    internal static bool TryGetInvariantCompareInfoInitializerFields(ClassInfo cls,
        out FieldInfo name, out FieldInfo sortName, out FieldInfo asciiOrdinal)
    {
        asciiOrdinal = null!;
        if (!TryGetInvariantCompareInfoFields(cls, out name, out sortName)) return false;
        foreach (var field in cls.Fields)
        {
            if (field.Name != "_isAsciiEqualityOrdinal") continue;
            if (asciiOrdinal is not null || field.DeclaringClass != cls || field.Handle.IsNil
                || field.IsStatic || field.IsLiteral || field.ByValArraySize >= 0)
                return false;
            var reader = cls.Module.Reader;
            var definition = reader.GetFieldDefinition(field.Handle);
            if (definition.GetDeclaringType() != cls.Handle
                || !reader.StringComparer.Equals(definition.Name, field.Name)
                || definition.Attributes != (FieldAttributes.Private | (FieldAttributes)0x0080)
                || !definition.GetMarshallingDescriptor().IsNil)
                return false;
            var blob = reader.GetBlobReader(definition.Signature);
            if (blob.RemainingBytes != 2 || blob.ReadByte() != 0x06 || blob.ReadByte() != 0x02
                || field.TypeReady && field.Type is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean })
                return false;
            asciiOrdinal = field;
        }
        return asciiOrdinal is not null;
    }

    internal static bool IsInvariantCompareInfoGetter(MethodInfo method)
    {
        var cls = method.DeclaringClass;
        // DateTimeFormatInfo owns managed fields. Its IL selects the culture by sort name.
        if (method.Name != "get_CompareInfo" || cls.FullName != "System.Globalization.CultureInfo"
            || method.Module.AssemblyName != "System.Private.CoreLib" || cls.Module != method.Module
            || cls.Handle.IsNil || method.Handle.IsNil || cls.IsValueType || cls.IsInterface
            || cls.GenericArity != 0 || cls.Context.TypeArgs.Length != 0
            || method.ImplAttributes != MethodImplAttributes.IL || method.Rva == 0 || method.PInvoke is not null)
            return false;
        var expected = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.NewSlot
            | MethodAttributes.HideBySig | MethodAttributes.SpecialName;
        var reader = method.Module.Reader;
        var owner = reader.GetTypeDefinition(cls.Handle);
        return method.Attributes == expected && owner.GetDeclaringType().IsNil
            && owner.GetGenericParameters().Count == 0
            && reader.StringComparer.Equals(owner.Namespace, "System.Globalization")
            && reader.StringComparer.Equals(owner.Name, "CultureInfo")
            && IsInvariantCompareInfoGetterSignature(reader.GetBlobReader(reader.GetMethodDefinition(method.Handle).Signature))
            && IsInvariantCompareInfoGetterDecodedSignature(method.Signature, method.Module)
            && TryGetInvariantCompareInfoFields(method.Signature.ReturnType.Class!, out _, out _);
    }

    internal static bool IsInvariantCompareInfoGetterSignature(BlobReader blob) =>
        blob.RemainingBytes >= 4 && blob.ReadByte() == 0x20 && blob.ReadByte() == 0
        && blob.ReadByte() == 0x12 && blob.TryReadCompressedInteger(out int token)
        && token > 0 && (token >> 2) != 0 && (token & 3) != 3 && blob.RemainingBytes == 0;

    internal static bool IsInvariantCompareInfoGetterDecodedSignature(MethodSignature<TypeDesc> signature, Module module)
        => signature.Header.RawValue == 0x20 && signature.GenericParameterCount == 0
            && signature.ParameterTypes.Length == 0
            && signature.ReturnType is { Kind: TypeKind.Class, Class: { } cls }
            && cls.Module == module && IsInvariantCompareInfoType(cls);

    // Only these two span entry points switch from the invariant branch to
    // their matching native helpers. Search and casing have separate contracts.
    internal static bool IsCollationSpanMethod(MethodInfo method, bool core)
    {
        bool compare = method.Name == (core ? "CompareStringCore" : "Compare");
        if (!compare && method.Name != (core ? "GetHashCodeOfStringCore" : "GetHashCode"))
            return false;
        // iOS CoreLib validates hybrid CompareOptions and strips symbols
        // before calling Foundation. Its helpers use the managed culture
        // name directly and do not require an ICU SortHandle.
        if (core && method.Module.Owner.UseAppleHybridDateData)
            return false;
        var cls = method.DeclaringClass;
        if (method.Module != cls.Module || method.Rva == 0 || method.IsStatic || method.IsSynthetic
            || method.Handle.IsNil || !IsInvariantCompareInfoType(cls)
            || (method.Attributes & MethodAttributes.MemberAccessMask) != (core ? MethodAttributes.Private : MethodAttributes.Public)
            || method.Signature.Header.RawValue != 0x20 || method.Signature.GenericParameterCount != 0
            || method.Signature.ReturnType is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Int32 })
            return false;
        var args = method.Signature.ParameterTypes;
        if (args.Length != (compare ? 3 : 2)
            || args[^1].Class is not { FullName: "System.Globalization.CompareOptions" } options
            || options.Module != cls.Module || !IsCharSpan(args[0]) || compare && !IsCharSpan(args[1]))
            return false;
        return TryGetInvariantCompareInfoFields(cls, out _, out _);

        bool IsCharSpan(TypeDesc t) =>
            t is { Kind: TypeKind.Class, Class: { } span } && span.Module == cls.Module
            && cls.Module.Owner.GenericDefFullName(span) == "System.ReadOnlySpan"
            && span.Context.TypeArgs is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Char }];
    }

    private static bool IsInvariantCompareInfoType(ClassInfo cls)
    {
        if (cls.FullName != "System.Globalization.CompareInfo" || cls.Module.AssemblyName != "System.Private.CoreLib"
            || cls.Handle.IsNil || cls.IsValueType || cls.IsEnum || cls.IsInterface
            || cls.GenericArity != 0 || cls.Context.TypeArgs.Length != 0)
            return false;
        var reader = cls.Module.Reader;
        var definition = reader.GetTypeDefinition(cls.Handle);
        return definition.GetDeclaringType().IsNil && definition.GetGenericParameters().Count == 0
            && (definition.Attributes & (TypeAttributes.Sealed | TypeAttributes.Abstract | TypeAttributes.LayoutMask | TypeAttributes.ClassSemanticsMask)) == TypeAttributes.Sealed
            && reader.StringComparer.Equals(definition.Namespace, "System.Globalization")
            && reader.StringComparer.Equals(definition.Name, "CompareInfo");
    }

    internal static bool TryGetInvariantCompareInfoFields(ClassInfo cls, out FieldInfo name, out FieldInfo sortName)
    {
        name = null!;
        sortName = null!;
        if (!IsInvariantCompareInfoType(cls)) return false;
        foreach (var field in cls.Fields)
        {
            if (field.Name is not ("m_name" or "_sortName")) continue;
            if (field.DeclaringClass != cls || field.Handle.IsNil || field.IsStatic || field.IsLiteral
                || field.ByValArraySize >= 0)
                return false;
            bool owned = false;
            foreach (var handle in cls.Module.Reader.GetTypeDefinition(cls.Handle).GetFields())
                if (handle == field.Handle) { owned = true; break; }
            if (!owned) return false;
            var definition = cls.Module.Reader.GetFieldDefinition(field.Handle);
            if (!cls.Module.Reader.StringComparer.Equals(definition.Name, field.Name)) return false;
            var expected = field.Name == "m_name" ? FieldAttributes.Private : FieldAttributes.Private | (FieldAttributes)0x0080;
            var blob = cls.Module.Reader.GetBlobReader(definition.Signature);
            if (definition.Attributes != expected || !definition.GetMarshallingDescriptor().IsNil
                || blob.RemainingBytes != 2 || blob.ReadByte() != 0x06 || blob.ReadByte() != 0x0E)
                return false;
            if (field.TypeReady && field.Type is not { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.String })
                return false;
            if (field.Name == "m_name")
            {
                if (name is not null) return false;
                name = field;
            }
            else
            {
                if (sortName is not null) return false;
                sortName = field;
            }
        }
        return name is not null && sortName is not null;
    }

    internal static string InvariantCompareInfoFactoryName(ClassInfo cls) => "dn2cpp_invariant_compare_info_" + cls.CppName;
}
