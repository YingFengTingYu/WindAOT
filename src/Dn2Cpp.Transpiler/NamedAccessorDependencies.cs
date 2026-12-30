using System.Reflection;
using System.Reflection.Metadata;

namespace Dn2Cpp;

// A real UnsafeAccessorType marker can name a target framework implementation
// without an AssemblyRef (needed to express otherwise circular references).
// Discover only the named identities; resolution is still restricted to the
// selected target framework / explicit application assembly set and the normal
// UnsafeAccessor binder still validates the actual member and signature.
internal static class NamedAccessorDependencies
{
    internal static IEnumerable<string> Read(MetadataReader reader)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var handle in reader.MethodDefinitions)
            names.UnionWith(Read(reader, handle));
        return names.OrderBy(n => n, StringComparer.Ordinal);
    }

    internal static string[] Read(MetadataReader reader, MethodDefinitionHandle handle)
    {
        if (handle.IsNil) return [];
        try
        {
            var method = reader.GetMethodDefinition(handle);
            if (method.RelativeVirtualAddress != 0 || (method.Attributes & MethodAttributes.Static) == 0
                || (method.Attributes & (MethodAttributes.Abstract | MethodAttributes.PinvokeImpl)) != 0
                || !method.GetCustomAttributes().Any(h =>
                    IsMarker(reader, reader.GetCustomAttribute(h), "UnsafeAccessorAttribute", false)))
                return [];

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var parameterHandle in method.GetParameters())
            {
                var parameter = reader.GetParameter(parameterHandle);
                foreach (var attributeHandle in parameter.GetCustomAttributes())
                {
                    var attribute = reader.GetCustomAttribute(attributeHandle);
                    if (!IsMarker(reader, attribute, "UnsafeAccessorTypeAttribute", true)) continue;
                    var blob = reader.GetBlobReader(attribute.Value);
                    if (blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not { } text ||
                        blob.ReadUInt16() != 0 || blob.RemainingBytes != 0 ||
                        !TypeName.TryParse(text, out var type)) continue;
                    Add(type, 0);
                }
            }
            return names.OrderBy(n => n, StringComparer.Ordinal).ToArray();

            void Add(TypeName name, int depth)
            {
                if (depth > 32) return;
                if (name.AssemblyName?.Name is { Length: > 0 } assembly &&
                    assembly.IndexOfAny(['/', '\\', ':', '\0']) < 0 &&
                    assembly is not ("." or ".."))
                    names.Add(assembly);
                if (name.IsSZArray) Add(name.GetElementType(), depth + 1);
                else if (name.IsConstructedGenericType)
                    foreach (var argument in name.GetGenericArguments()) Add(argument, depth + 1);
            }
        }
        catch (BadImageFormatException) { return []; }
    }

    private static bool IsMarker(MetadataReader reader, CustomAttribute attr, string name, bool stringArgument)
    {
        StringHandle constructorName;
        BlobHandle signature;
        EntityHandle parent;
        if (attr.Constructor.Kind == HandleKind.MethodDefinition)
        {
            var constructor = reader.GetMethodDefinition((MethodDefinitionHandle)attr.Constructor);
            (constructorName, signature, parent) = (constructor.Name, constructor.Signature, constructor.GetDeclaringType());
        }
        else if (attr.Constructor.Kind == HandleKind.MemberReference)
        {
            var member = reader.GetMemberReference((MemberReferenceHandle)attr.Constructor);
            (constructorName, signature, parent) = (member.Name, member.Signature, member.Parent);
        }
        else return false;
        if (!reader.StringComparer.Equals(constructorName, ".ctor") || !IsCoreType(reader, parent, name)) return false;
        var sig = reader.GetBlobReader(signature);
        if (sig.ReadByte() != 0x20 || sig.ReadCompressedInteger() != 1 ||
            sig.ReadByte() != (byte)SignatureTypeCode.Void) return false;
        if (stringArgument)
        {
            if (sig.ReadByte() != (byte)SignatureTypeCode.String) return false;
        }
        else if (sig.ReadByte() != (byte)SignatureTypeKind.ValueType ||
            !IsCoreType(reader, sig.ReadTypeHandle(), "UnsafeAccessorKind")) return false;
        return sig.RemainingBytes == 0;
    }

    private static bool IsCoreType(MetadataReader reader, EntityHandle handle, string name)
    {
        const string ns = "System.Runtime.CompilerServices";
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            if (!reader.IsAssembly) return false;
            var assembly = reader.GetAssemblyDefinition();
            var type = reader.GetTypeDefinition((TypeDefinitionHandle)handle);
            return reader.StringComparer.Equals(assembly.Name, "System.Private.CoreLib") &&
                TargetFrameworkAssets.PublicKeyToken(reader, assembly) == 0x7cec85d7bea7798eUL &&
                type.GetDeclaringType().IsNil && reader.StringComparer.Equals(type.Namespace, ns) &&
                reader.StringComparer.Equals(type.Name, name);
        }
        if (handle.Kind != HandleKind.TypeReference) return false;
        var reference = reader.GetTypeReference((TypeReferenceHandle)handle);
        if (!reader.StringComparer.Equals(reference.Namespace, ns) ||
            !reader.StringComparer.Equals(reference.Name, name) ||
            reference.ResolutionScope.Kind != HandleKind.AssemblyReference) return false;
        var scope = (AssemblyReferenceHandle)reference.ResolutionScope;
        if (TargetFrameworkAssets.IsCoreLibReference(reader, scope)) return true;
        var identity = reader.GetAssemblyReference(scope);
        // SDK-compiled user assemblies use the signed System.Runtime facade.
        return reader.StringComparer.Equals(identity.Name, "System.Runtime") && identity.Culture.IsNil &&
            (identity.Flags & AssemblyFlags.PublicKey) == 0 &&
            Convert.ToHexString(reader.GetBlobBytes(identity.PublicKeyOrToken)) == "B03F5F7F11D50A3A";
    }
}
