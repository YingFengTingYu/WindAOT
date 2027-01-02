using System.Reflection.Metadata;

namespace Dn2Cpp;

internal static partial class CoreIntrinsics
{
    internal static bool CanWidenInteger128(TypeDesc source) =>
        source.Kind == TypeKind.Primitive && (IsIntegerPrimitiveCode(source.Primitive) || source.Primitive == PrimitiveTypeCode.Char);

    internal static bool IsPrimitiveWideConversionTarget(TypeDesc type)
    {
        if (type is not { Kind: TypeKind.Class, IsCanonPlaceholder: false, Class: { } target }
            || !target.IsValueType || target.IsInterface || target.IsEnum || target.IsByRefLike
            || target.Handle.IsNil || target.GenericArity != 0 || target.Context.TypeArgs.Length != 0
            || target.Context.MethodArgs.Length != 0) return false;
        string assembly;
        string ns;
        string name;
        switch (target.FullName)
        {
            case "System.Int128": assembly = "System.Private.CoreLib"; ns = "System"; name = "Int128"; break;
            case "System.UInt128": assembly = "System.Private.CoreLib"; ns = "System"; name = "UInt128"; break;
            case "System.Half": assembly = "System.Private.CoreLib"; ns = "System"; name = "Half"; break;
            case "System.Runtime.InteropServices.NFloat": assembly = "System.Private.CoreLib"; ns = "System.Runtime.InteropServices"; name = "NFloat"; break;
            case "System.Numerics.BigInteger": assembly = "System.Runtime.Numerics"; ns = "System.Numerics"; name = "BigInteger"; break;
            default: return false;
        }
        var reader = target.Module.Reader;
        return target.Module.AssemblyName == assembly && reader.IsAssembly
            && reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, assembly)
            && BinaryIntegerEndianContract.IsNamedType(reader, target.Handle, ns, name)
            && reader.GetTypeDefinition(target.Handle).GetGenericParameters().Count == 0;
    }

    internal static bool IsPrimitiveWideConversionSlotFamily(MethodInfo method) =>
        PrimitiveWideConversionContract.IsSlot(method.Name)
        && method.Module.Owner.GenericDefFullName(method.DeclaringClass) == "System.Numerics.INumberBase"
        && method.DeclaringClass.Context.TypeArgs is [var source] && WideConversionOwner(source) is { } owner
        && method.Context.MethodArgs is [var target] && IsWideConversionPair(owner, target);

    internal static string? WideConversionOwner(TypeDesc type) => type switch
    {
        { Kind: TypeKind.Primitive } => PrimitiveWideConversionContract.Owner(type.Primitive),
        { Kind: TypeKind.Class, Class: { FullName: "System.Decimal", Module.AssemblyName: "System.Private.CoreLib" } } => "System.Decimal",
        _ => null,
    };

    // A closed non-CoreLib numeric reference type can participate in the same
    // genuine primitive conversion MethodImpl. Check the actual inherited
    // INumberBase<TSelf> interface identity rather than recognizing a user name.
    // Reject all canonical/open/malformed shapes; no synthetic success/failure.
    private static bool IsClosedNumericReferenceTarget(TypeDesc type)
    {
        if (type is not { Kind: TypeKind.Class, IsCanonPlaceholder: false, Class: { } target }
            || target.IsValueType || target.IsInterface || target.IsAbstract || target.IsByRefLike
            || target.Handle.IsNil || target.Module.AssemblyName == "System.Private.CoreLib"
            || !target.ShapeReady || Compilation.ContainsCanonPlaceholder(type) || Compilation.ContainsGenericVar(type))
            return false;
        var pending = new Stack<ClassInfo>();
        var seen = new HashSet<ClassInfo>();
        pending.Push(target);
        while (pending.Count != 0)
        {
            var candidate = pending.Pop();
            if (!seen.Add(candidate) || !candidate.ShapeReady) continue;
            if (candidate.IsInterface && candidate.Module.AssemblyName == "System.Private.CoreLib"
                && !candidate.Handle.IsNil
                && candidate.Context.TypeArgs is [{ Kind: TypeKind.Class, IsCanonPlaceholder: false, Class: var self }]
                && self == target
                && BinaryIntegerEndianContract.IsNamedType(candidate.Module.Reader, candidate.Handle,
                    "System.Numerics", "INumberBase`1"))
                return true;
            foreach (var implemented in candidate.Interfaces) pending.Push(implemented);
            if (candidate.BaseClass is { } parent) pending.Push(parent);
        }
        return false;
    }

    internal static bool IsWideConversionPair(string owner, TypeDesc other) =>
        IsPrimitiveWideConversionTarget(other) || IsClosedNumericReferenceTarget(other)
        || owner == "System.Decimal" && other is { Kind: TypeKind.Primitive, IsCanonPlaceholder: false,
            Primitive: PrimitiveTypeCode.IntPtr or PrimitiveTypeCode.UIntPtr }
        || owner is "System.IntPtr" or "System.UIntPtr" && WideConversionOwner(other) == "System.Decimal";

    private static bool IsPrimitiveWideConversionBodyCandidate(MethodInfo method) =>
        PrimitiveWideConversionContract.IsBodyName(method.DeclaringClass.FullName, method.Name)
        && method.Context.MethodArgs is [var target] && IsWideConversionPair(method.DeclaringClass.FullName, target);

    internal static bool IsPrimitiveWideConversionSignature(MethodSignature<TypeDesc> signature, string owner, TypeDesc target, bool from = false) =>
        signature.Header.RawValue == 0x10 && signature.GenericParameterCount == 1 && signature.RequiredParameterCount == 2
        && signature.ReturnType is { Kind: TypeKind.Primitive, Primitive: PrimitiveTypeCode.Boolean, IsCanonPlaceholder: false }
        && signature.ParameterTypes is [{ IsCanonPlaceholder: false } value,
            { Kind: TypeKind.ByRef, IsCanonPlaceholder: false, Element: { IsCanonPlaceholder: false } output }]
        && WideConversionOwner(from ? output : value) == owner
        && SameConversionType(from ? value : output, target);

    internal static bool SameConversionType(TypeDesc a, TypeDesc b) =>
        a.Kind == b.Kind && (a.Kind == TypeKind.Class ? a.Class == b.Class : a.Primitive == b.Primitive);

    internal static bool IsPrimitiveWideConversionBody(MethodInfo method)
    {
        if (!IsPrimitiveWideConversionBodyCandidate(method)) return false;
        var owner = method.DeclaringClass;
        if (!IsScalarNumericLeafOwner(owner) || method.Module != owner.Module || method.Handle.IsNil
            || method.IsSynthetic || method.PInvoke is not null || method.Context.TypeArgs.Length != 0
            || !IsPrimitiveWideConversionSignature(method.Signature, owner.FullName,
                method.Context.MethodArgs[0], PrimitiveWideConversionContract.From(method.Name))) return false;
        var definition = method.Module.Reader.GetMethodDefinition(method.Handle);
        return definition.GetDeclaringType() == owner.Handle && definition.RelativeVirtualAddress == method.Rva
            && definition.Attributes == method.Attributes && definition.ImplAttributes == method.ImplAttributes
            && PrimitiveWideConversionContract.IsBodyDefinition(method.Module.Reader, method.Handle, owner.FullName, method.Name);
    }

    internal static void ValidatePrimitiveWideConversionBody(MethodInfo method)
    {
        // Open and unrelated instantiations retain their existing ownership policy.
        if (IsPrimitiveWideConversionBodyCandidate(method) && !IsPrimitiveWideConversionBody(method))
            throw new NotSupportedException("Primitive wide conversion requires its exact closed CoreLib body");
    }
}
