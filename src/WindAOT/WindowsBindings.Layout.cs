using System.Reflection;
using System.Reflection.Metadata;
using Sig = System.Reflection.Metadata.SignatureTypeCode;

namespace WindAOT;

internal sealed partial class WindowsBindings
{
    // Compare the ordered ABI fields, not projected type or field names. A
    // record made of floats cannot be replaced by a byte buffer of equal
    // size: some ABIs pass homogeneous float aggregates in registers.
    private sealed record Layout(string Name, string[] Fields);
    private readonly List<Layout> layouts = new();

    private string LayoutDifference(string[] expected, string[] actual)
    {
        if (layouts.Count == 0) return "";
        var names = expected.Concat(actual).Select(t => t.TrimEnd('*')).ToHashSet(StringComparer.Ordinal);
        // Nested structures precede their owners in the declarations.
        foreach (var layout in layouts.AsEnumerable().Reverse())
            if (names.Contains(layout.Name)) names.UnionWith(layout.Fields);
        return string.Concat(layouts.Where(l => names.Contains(l.Name))
            .Select(l => $" {l.Name} = ({string.Join(", ", l.Fields)})."));
    }

    private sealed class WireTypes(MetadataReader md, List<Layout> layouts,
        Dictionary<string, TypeDefinition>? sdk = null)
    {
        // Both managed and WinMD signatures can reuse the same type many
        // times. Keep handles local to their metadata reader.
        private readonly Dictionary<TypeDefinition, string?> resolved = new();

        internal string Value(EntityHandle token, int depth = 0)
        {
            string? name = TypeName(md, token)?.TrimStart('.');
            if (name == "System.Guid" && token.Kind == HandleKind.TypeReference)
            {
                // Guid is a WinRT primitive encoded as an mscorlib TypeRef.
                var scope = md.GetTypeReference((TypeReferenceHandle)token).ResolutionScope;
                if (scope.Kind == HandleKind.AssemblyReference &&
                    md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name)
                        is "mscorlib" or "System.Runtime" or "System.Private.CoreLib" or "netstandard")
                    return "GUID";
            }

            TypeDefinition type;
            if (sdk != null)
            {
                if (name == null || !sdk.TryGetValue(name, out type))
                    throw new NotSupportedException($"Unknown Windows ABI value type '{name}'.");
            }
            else if (token.Kind == HandleKind.TypeDefinition)
                type = md.GetTypeDefinition((TypeDefinitionHandle)token);
            else
                throw new NotSupportedException($"Declare the raw Windows ABI value type '{name}' in the importing assembly.");

            if (resolved.TryGetValue(type, out string? wire))
                return wire ?? throw new BadImageFormatException($"Recursive Windows ABI layout '{name}'.");
            if (depth >= 32) throw new NotSupportedException($"Excessive nesting in Windows ABI layout '{name}'.");
            resolved.Add(type, null);
            if (TypeName(md, type.BaseType) == "System.Enum")
                wire = EnumType(type, name);
            else
                wire = Structure(type, name, depth);
            resolved[type] = wire;
            return wire;
        }

        private string EnumType(TypeDefinition type, string? name)
        {
            foreach (var h in type.GetFields())
            {
                var field = md.GetFieldDefinition(h);
                if ((field.Attributes & FieldAttributes.Static) != 0 || !md.StringComparer.Equals(field.Name, "value__"))
                    continue;
                var signature = md.GetBlobReader(field.Signature);
                if (signature.ReadSignatureHeader().Kind != SignatureKind.Field || signature.RemainingBytes != 1)
                    break;
                byte raw = signature.ReadByte();
                if (raw is (byte)Sig.Int32 or (byte)Sig.UInt32) return Scalar(raw, 0);
            }
            throw new NotSupportedException($"Expected a WinRT Int32 or UInt32 enum, found '{name}'.");
        }

        private string Structure(TypeDefinition type, string? name, int depth)
        {
            if (TypeName(md, type.BaseType) != "System.ValueType" ||
                (type.Attributes & TypeAttributes.LayoutMask) != TypeAttributes.SequentialLayout ||
                !type.GetLayout().IsDefault || type.GetGenericParameters().Count != 0 ||
                type.GetCustomAttributes().Select(md.GetCustomAttribute).Any(a =>
                    IsAttribute(md, a, "System.Runtime.CompilerServices.InlineArrayAttribute") ||
                    IsAttribute(md, a, "System.Runtime.CompilerServices.IsByRefLikeAttribute")))
                throw new NotSupportedException($"Expected a sequential Windows ABI structure with default packing: '{name}'.");

            var fields = new List<string>();
            foreach (var h in type.GetFields())
            {
                var field = md.GetFieldDefinition(h);
                if ((field.Attributes & FieldAttributes.Static) != 0) continue;
                var blob = md.GetBlobReader(field.Signature);
                if (!field.GetMarshallingDescriptor().IsNil || field.GetOffset() >= 0 ||
                    blob.ReadSignatureHeader().Kind != SignatureKind.Field)
                    throw new NotSupportedException($"Unsupported field layout in Windows ABI structure '{name}'.");
                byte raw = blob.ReadByte();
                fields.Add(raw switch
                {
                    (byte)SignatureTypeKind.ValueType => Value(blob.ReadTypeHandle(), depth + 1),
                    (byte)Sig.Boolean when sdk != null => "uint8_t",
                    (byte)Sig.Char when sdk != null => "uint16_t",
                    _ => Scalar(raw, fields.Count)
                });
                if (blob.RemainingBytes != 0)
                    throw new BadImageFormatException($"Trailing bytes in Windows ABI field signature for '{name}'.");
            }
            if (fields.Count == 0)
                throw new NotSupportedException($"Empty Windows ABI structure '{name}'.");
            foreach (var layout in layouts)
                if (layout.Fields.SequenceEqual(fields)) return layout.Name;
            string wire = "WindAbiValue" + layouts.Count;
            layouts.Add(new(wire, fields.ToArray()));
            return wire;
        }
    }
}
