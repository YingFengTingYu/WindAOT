using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// A library may have been compiled against an earlier version of another
// application's interface. Use the declared metadata on both sides of the diet.
// Limit this proof to ordinary, non-generic instance methods on a non-generic
// interface with an existing same-arity overload. A failed lookup alone is not
// evidence of a missing method (for example, an unresolved assembly).
internal static class InterfaceMethodBinding
{
    internal static string? MissingOverload(MetadataReader caller, MemberReferenceHandle reference,
        MetadataReader provider, TypeDefinitionHandle owner)
    {
        var member = caller.GetMemberReference(reference);
        if (member.Parent.Kind != HandleKind.TypeReference || member.GetKind() != MemberReferenceKind.Method)
            return null;
        var type = provider.GetTypeDefinition(owner);
        if ((type.Attributes & TypeAttributes.Interface) == 0 || type.GetGenericParameters().Count != 0)
            return null;
        string name = caller.GetString(member.Name);
        var expected = member.DecodeMethodSignature(RawSignatureProvider.Instance, null);
        if (expected.Header.RawValue != 0x20 || expected.GenericParameterCount != 0)
            return null;
        bool found = false;
        foreach (var handle in type.GetMethods())
        {
            var method = provider.GetMethodDefinition(handle);
            if (!provider.StringComparer.Equals(method.Name, name)) continue;
            var actual = method.DecodeSignature(RawSignatureProvider.Instance, null);
            if (actual.Header.RawValue != expected.Header.RawValue || actual.GenericParameterCount != 0
                || actual.ParameterTypes.Length != expected.ParameterTypes.Length) continue;
            if (actual.ReturnType == expected.ReturnType && actual.ParameterTypes.SequenceEqual(expected.ParameterTypes))
                return null;
            found = true;
        }
        if (!found) return null;
        return $"{expected.ReturnType} {RawSignatureProvider.TypeDefinitionName(provider, owner)}.{name}(" +
            string.Join(", ", expected.ParameterTypes) + ")";
    }
}
