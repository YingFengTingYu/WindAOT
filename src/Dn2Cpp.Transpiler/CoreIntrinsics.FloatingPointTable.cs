using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    // A private floating-point table on a static CoreLib facade has no
    // receiver ABI. Keep its managed body so the ordinary span, RVA and
    // byte-order rules also apply when a lookup is factored into a getter.
    private static bool IsFloatingPointTableGetter(MethodInfo method)
    {
        const MethodAttributes getter = MethodAttributes.Private | MethodAttributes.Static
            | MethodAttributes.HideBySig | MethodAttributes.SpecialName;
        if (method.Attributes != getter || !method.Name.StartsWith("get_", StringComparison.Ordinal)
            || method.Module.AssemblyName != "System.Private.CoreLib" || method.IsSynthetic
            || method.Handle.IsNil || method.Rva == 0 || method.PInvoke is not null
            || method.ImplAttributes != MethodImplAttributes.IL
            || method.Context.MethodArgs.Length != 0)
            return false;

        var owner = method.DeclaringClass;
        if (owner.Module != method.Module || owner.Handle.IsNil || !owner.IsAbstract || !owner.IsSealed
            || owner.GenericArity != 0 || owner.Context.TypeArgs.Length != 0
            || !IsIntrinsicType(owner.FullName) || owner.DeclaredStaticCctor is not null)
            return false;

        var signature = method.Signature;
        return signature.Header.RawValue == 0 && signature.GenericParameterCount == 0
            && signature.ParameterTypes.Length == 0
            && signature.ReturnType is { Kind: TypeKind.Class, IsCanonPlaceholder: false, Class: { } span }
            && span.Module == method.Module && span.Module.Owner.GenericDefFullName(span) == "System.ReadOnlySpan"
            && span.Context.TypeArgs is [{ Kind: TypeKind.Primitive, IsCanonPlaceholder: false,
                Primitive: PrimitiveTypeCode.Single or PrimitiveTypeCode.Double }];
    }
}
