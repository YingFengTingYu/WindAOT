using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // Single-argument range sinks construct an ArgumentOutOfRangeException
    // from the caller's parameter name and the module's own resource string.
    private static bool IsParameterNameRangeThrow(MethodInfo method)
    {
        if (method.DeclaringClass.FullName != "System.ThrowHelper"
            || method.Module.AssemblyName != "System.Private.CoreLib"
            || !method.Name.StartsWith("ThrowArgumentOutOfRange", StringComparison.Ordinal)
            || method.DeclaringClass.Module != method.Module || method.Handle.IsNil || method.IsSynthetic
            || method.Rva == 0 || method.PInvoke is not null || !method.IsStatic || method.IsVirtual
            || method.Context.TypeArgs.Length != 0 || method.Context.MethodArgs.Length != 0)
            return false;
        var sig = method.Signature;
        return sig.Header.RawValue == 0 && sig.GenericParameterCount == 0 && sig.ReturnType.IsVoid
            && sig.ParameterTypes is [{ Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.String }];
    }

    internal static bool IsRangeThrowManagedBody(MethodInfo method)
    {
        var owner = method.DeclaringClass;
        if (!RangeThrowManagedBodyContract.IsName(owner.FullName, method.Name)
            || method.Module != owner.Module || owner.Handle.IsNil || method.Handle.IsNil
            || method.IsSynthetic || method.PInvoke is not null || owner.IsValueType || owner.IsInterface
            || owner.GenericArity != 0 || owner.Context.TypeArgs.Length != 0 || owner.Context.MethodArgs.Length != 0
            || method.Context.TypeArgs.Length != 0 || method.Context.MethodArgs is not [var argument]
            || !IsRangeThrowManagedArgument(argument)
            || !RangeThrowManagedBodyContract.IsDefinition(method.Module.Reader, method.Handle))
            return false;
        var definition = method.Module.Reader.GetMethodDefinition(method.Handle);
        return definition.GetDeclaringType() == owner.Handle && definition.Attributes == method.Attributes
            && definition.ImplAttributes == method.ImplAttributes && definition.RelativeVirtualAddress == method.Rva
            && IsRangeThrowManagedSignature(method.Name, method.Signature, argument);
    }

    internal static bool IsRangeThrowManagedSignature(string name, MethodSignature<TypeDesc> signature, TypeDesc argument)
    {
        if (signature.Header.RawValue != 0x10 || signature.GenericParameterCount != 1
            || signature.RequiredParameterCount != signature.ParameterTypes.Length || !signature.ReturnType.IsVoid)
            return false;
        var ps = signature.ParameterTypes;
        if (name == RangeThrowManagedBodyContract.InvalidEnum)
            return ps.Length == 2 && SameRangeThrowArgument(ps[0], argument) && ps[1].IsString;
        return name == RangeThrowManagedBodyContract.Range && ps.Length == 4 && ps[0].IsString
            && SameRangeThrowArgument(ps[1], argument)
            && SameRangeThrowArgument(ps[2], argument)
            && SameRangeThrowArgument(ps[3], argument);
    }

    internal static bool IsRangeThrowManagedArgument(TypeDesc argument) => argument.Kind switch
    {
        TypeKind.Primitive => argument.Primitive is not (PrimitiveTypeCode.Void or PrimitiveTypeCode.TypedReference),
        TypeKind.Class => argument.Class is { IsByRefLike: false },
        TypeKind.GenericVar => true,
        TypeKind.SZArray or TypeKind.MDArray => argument.Element is { } element && IsRangeThrowManagedArgument(element),
        _ => false,
    };

    internal static bool SameRangeThrowArgument(TypeDesc left, TypeDesc right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Kind != right.Kind || left.IsCanonPlaceholder != right.IsCanonPlaceholder
            || left.CanonAnyIndex != right.CanonAnyIndex)
            return false;
        return left.Kind switch
        {
            TypeKind.Primitive => left.Primitive == right.Primitive,
            TypeKind.Class => left.Class == right.Class,
            TypeKind.GenericVar => left.GenVarIndex == right.GenVarIndex && left.GenVarIsMethod == right.GenVarIsMethod,
            TypeKind.SZArray or TypeKind.MDArray => left.Rank == right.Rank
                && left.Element is { } le && right.Element is { } re && SameRangeThrowArgument(le, re),
            _ => false,
        };
    }
}
