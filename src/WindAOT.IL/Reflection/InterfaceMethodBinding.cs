using System.Buffers.Binary;
using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// A lookup failure alone is insufficient. Prove displacement against the
// selected declaration before stripping and never bind by name + arity alone.
internal static class MethodReferenceBinding
{
    internal static bool Upgraded(MetadataReader caller, AssemblyReferenceHandle scope, MetadataReader provider) =>
        caller.GetAssemblyReference(scope).Version < provider.GetAssemblyDefinition().Version
        && SameIdentity(caller, scope, provider);

    private static bool SameIdentity(MetadataReader caller, AssemblyReferenceHandle scope, MetadataReader provider)
    {
        var reference = caller.GetAssemblyReference(scope);
        var definition = provider.GetAssemblyDefinition();
        if (definition.Version < reference.Version
            || !string.Equals(caller.GetString(reference.Name), provider.GetString(definition.Name), StringComparison.OrdinalIgnoreCase)
            || !string.Equals(caller.GetString(reference.Culture), provider.GetString(definition.Culture), StringComparison.OrdinalIgnoreCase))
            return false;

        // Strong-name tokens identify assemblies. A missing token must not
        // silently match a different signing identity, in either direction.
        var key = caller.GetBlobReader(reference.PublicKeyOrToken);
        bool full = (reference.Flags & AssemblyFlags.PublicKey) != 0;
        if ((definition.Flags & AssemblyFlags.PublicKey) == 0)
            return definition.PublicKey.IsNil && !full && key.Length == 0;
        if (definition.PublicKey.IsNil || key.Length == 0) return false;
        if (full)
            return caller.GetBlobBytes(reference.PublicKeyOrToken).AsSpan().SequenceEqual(provider.GetBlobBytes(definition.PublicKey));
        return key.Length == 8 && BinaryPrimitives.ReverseEndianness(key.ReadUInt64())
            == TargetFrameworkAssets.PublicKeyToken(provider, definition);
    }

    internal static string? MissingOverload(MetadataReader caller, MemberReferenceHandle reference,
        MetadataReader provider, TypeDefinitionHandle owner, bool original = false, bool token = false)
    {
        var member = caller.GetMemberReference(reference);
        if (member.Parent.Kind != HandleKind.TypeReference || member.GetKind() != MemberReferenceKind.Method)
            return null;
        var parent = caller.GetTypeReference((TypeReferenceHandle)member.Parent);
        var type = provider.GetTypeDefinition(owner);
        if (parent.ResolutionScope.Kind != HandleKind.AssemblyReference || type.IsNested
            || type.GetGenericParameters().Count != 0
            || !provider.StringComparer.Equals(type.Name, caller.GetString(parent.Name))
            || !provider.StringComparer.Equals(type.Namespace, caller.GetString(parent.Namespace)))
            return null;
        var scope = (AssemblyReferenceHandle)parent.ResolutionScope;
        bool upgrade = original && caller.GetAssemblyReference(scope).Version < provider.GetAssemblyDefinition().Version;
        if (token && !upgrade) return null;
        string name = caller.GetString(member.Name);
        if ((type.Attributes & TypeAttributes.Interface) != 0)
        {
            // MemberRef resolution walks Extends, not InterfaceImpl (see
            // EcmaModule.ResolveMemberReference). An implemented interface
            // contributes dispatch slots, not declarations on this owner.
            if (!type.BaseType.IsNil) return null;
        }
        else
        {
            // A method could have moved up the base chain. Exclude inherited
            // members unless the base and its callable names are both known.
            if (!upgrade || name is "Equals" or "GetHashCode" or "GetType" or "ToString"
                or "Finalize" or "MemberwiseClone" or "ReferenceEquals"
                || type.BaseType.Kind != HandleKind.TypeReference)
                return null;
            var parentType = (TypeReferenceHandle)type.BaseType;
            if (!RawTypeIdentity.IsRuntimeSystemTypeReference(provider, parentType, "Object")
                && !RawTypeIdentity.IsRuntimeSystemTypeReference(provider, parentType, "ValueType"))
                return null;
        }
        var expected = member.DecodeMethodSignature(RawSignatureProvider.Instance, null);
        if (expected.GenericParameterCount != 0 || expected.Header.RawValue != 0x20
            && !(upgrade && expected.Header.RawValue == 0)) return null;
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
        // Same-version interface mismatches require retained overload evidence.
        // Only an original, newer provider can prove a complete removal.
        if (!found && !upgrade || !SameIdentity(caller, scope, provider)) return null;
        return $"{expected.ReturnType} {RawSignatureProvider.TypeDefinitionName(provider, owner)}.{name}(" +
            string.Join(", ", expected.ParameterTypes) + ")";
    }
}
