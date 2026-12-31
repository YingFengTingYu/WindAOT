using System.Globalization;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Security.Cryptography;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

/// <summary>One immutable command-line ILLink substitution document.</summary>
public sealed class SubstitutionFile
{
    public string FileName { get; }
    public string Sha256 { get; }
    internal LinkNode Root { get; }

    public SubstitutionFile(string path)
    {
        FileName = Path.GetFileName(path);
        var bytes = File.ReadAllBytes(path);
        Sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        Root = Parse(path, bytes);
    }

    internal static LinkNode Parse(string origin, byte[] bytes)
    {
        using var input = new StreamReader(new MemoryStream(bytes));
        var root = LinkXml.Parse(origin, input, maxDepth: 32);
        if (root.Name != "linker")
            throw new NotSupportedException($"Invalid linker substitutions in {origin}.");
        return root;
    }
}

// Bind to the final module's metadata, after any ILDiet token remapping.
// Embedded documents can only affect their owner. External documents apply
// in order, so a later stub overrides the previous one for the same method.
internal sealed class BodySubstitutions
{
    private readonly Dictionary<MethodDefinitionHandle, int?> _methods = new();
    private readonly HashSet<MethodDefinitionHandle> _nullary = new();
    private readonly Dictionary<FieldDefinitionHandle, int> _fields = new();
    internal readonly HashSet<string> RemovedResources = new(StringComparer.Ordinal);

    internal void Apply(Module module, LinkNode root, string origin,
        IReadOnlyDictionary<string, bool> switches, bool embedded)
    {
        if (!Enabled(root)) return;
        var reader = module.Reader;
        foreach (var assembly in root.Children)
        {
            if (assembly.Name != "assembly" || !Enabled(assembly)
                || assembly.Attr("fullname") is not { Length: > 0 } name)
                continue;
            if (string.Equals(name.Split(',')[0].Trim(), module.AssemblyName, StringComparison.OrdinalIgnoreCase))
                ApplyAssembly(assembly);
        }
        if (embedded) ApplyAssembly(root);

        bool Enabled(LinkNode node) => LinkXml.FeatureEnabled(node, origin, switches);

        void ApplyAssembly(LinkNode assembly)
        {
            foreach (var node in assembly.Children)
            {
                if (!Enabled(node)) continue;
                if (node.Name == "resource" && node.Attr("action") == "remove"
                    && node.Attr("name") is { Length: > 0 } resource)
                    RemovedResources.Add(resource);
                if (node.Name != "type" || node.Attr("fullname") is not { Length: > 0 } name)
                    continue;
                var owner = FindType(reader, name);
                if (owner.IsNil) continue;
                var type = reader.GetTypeDefinition(owner);
                foreach (var member in node.Children)
                {
                    if (!Enabled(member)) continue;
                    if (member.Name == "method" && member.Attr("signature") is { Length: > 0 } signature)
                    {
                        foreach (var handle in type.GetMethods())
                        {
                            var method = reader.GetMethodDefinition(handle);
                            if (!PreservationReader.EmbeddedSignatureMatches(reader, owner, handle,
                                reader.GetString(method.Name), signature))
                                continue;
                            if (member.Attr("body") != "stub" || method.RelativeVirtualAddress == 0)
                                throw new NotSupportedException($"{origin}: unsupported body substitution for {name}.{signature}");
                            var decoded = method.DecodeSignature(RawSignatureProvider.ILLink, null);
                            if (!decoded.Header.IsInstance && decoded.ParameterTypes.Length == 0
                                && (method.Attributes & MethodAttributes.Virtual) == 0)
                                _nullary.Add(handle);
                            string result = decoded.ReturnType;
                            _methods[handle] = result == "System.Void" ? null : Constant(result, member.Attr("value"));
                            break;
                        }
                    }
                    else if (member.Name == "field" && member.Attr("name") is { Length: > 0 } fieldName)
                    {
                        foreach (var handle in type.GetFields())
                        {
                            var field = reader.GetFieldDefinition(handle);
                            if (!reader.StringComparer.Equals(field.Name, fieldName)) continue;
                            if ((field.Attributes & (FieldAttributes.Static | FieldAttributes.Literal)) != FieldAttributes.Static
                                || member.Attr("value") is not { Length: > 0 } value
                                || string.Equals(member.Attr("initialize"), "true", StringComparison.OrdinalIgnoreCase))
                                throw new NotSupportedException($"{origin}: unsupported field substitution for {name}.{fieldName}");
                            _fields[handle] = Constant(field.DecodeSignature(RawSignatureProvider.ILLink, null), value);
                            break;
                        }
                    }
                }
            }
        }

        int Constant(string type, string? text)
        {
            if (type == "System.Boolean" && bool.TryParse(text, out bool flag))
                return flag ? 1 : 0;
            if (type is not ("System.Boolean" or "System.Int32"))
            {
                var handle = FindType(reader, type);
                if (handle.IsNil || !IsInt32Enum(reader, handle))
                    throw new NotSupportedException($"{origin}: unsupported substitution type {type}");
                foreach (var field in reader.GetTypeDefinition(handle).GetFields())
                {
                    var member = reader.GetFieldDefinition(field);
                    if (text == null || !reader.StringComparer.Equals(member.Name, text)
                        || member.GetDefaultValue().IsNil) continue;
                    var constant = reader.GetConstant(member.GetDefaultValue());
                    if (constant.TypeCode == ConstantTypeCode.Int32)
                        return reader.GetBlobReader(constant.Value).ReadInt32();
                }
            }
            if (string.IsNullOrEmpty(text)) return 0;
            if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                return number;
            throw new NotSupportedException($"{origin}: invalid substitution value '{text}' for {type}");
        }
    }

    private static TypeDefinitionHandle FindType(MetadataReader reader, string name)
    {
        foreach (var handle in reader.TypeDefinitions)
            if (RawSignatureProvider.TypeDefinitionName(reader, handle, '/') == name)
                return handle;
        return default;
    }

    internal static bool IsInt32Enum(MetadataReader reader, TypeDefinitionHandle handle)
    {
        var type = reader.GetTypeDefinition(handle);
        if (type.BaseType.Kind != HandleKind.TypeReference) return false;
        var parent = reader.GetTypeReference((TypeReferenceHandle)type.BaseType);
        if (!reader.StringComparer.Equals(parent.Namespace, "System")
            || !reader.StringComparer.Equals(parent.Name, "Enum")) return false;
        foreach (var field in type.GetFields())
        {
            var definition = reader.GetFieldDefinition(field);
            if ((definition.Attributes & FieldAttributes.Static) == 0)
                return definition.DecodeSignature(RawSignatureProvider.ILLink, null) == "System.Int32";
        }
        return false;
    }

    internal int? ConstantAt(Instruction instruction)
    {
        // A binary comparison can look back two instructions only if each
        // producer pushes one value without consuming the other operand.
        if (instruction.OpCode == ILOpCode.Call && (uint)instruction.Token >> 24 == 0x06)
        {
            var handle = (MethodDefinitionHandle)SRME.EntityHandle(instruction.Token);
            return _nullary.Contains(handle) ? _methods.GetValueOrDefault(handle) : null;
        }
        if (instruction.OpCode == ILOpCode.Ldsfld && (uint)instruction.Token >> 24 == 0x04
            && _fields.TryGetValue((FieldDefinitionHandle)SRME.EntityHandle(instruction.Token), out int value))
            return value;
        return null;
    }

    // A method definition can share its original RVA with another definition.
    // Keep the replacement keyed by MethodDef and feed the same IL to the
    // scanner, preinitializer and emitter. A small private blob heap gives SRM
    // stable backing storage without modifying or repacking the input image.
    private MetadataReaderProvider? _storage;
    private readonly Dictionary<MethodDefinitionHandle, BlobHandle> _bodies = new();

    internal void Seal(Module module)
    {
        if (_methods.Count == 0) return;
        var metadata = new MetadataBuilder();
        metadata.AddModule(0, metadata.GetOrAddString("Substitutions"), default, default, default);
        foreach (var (method, value) in _methods)
        {
            // NativeAOT consults explicit substitutions before deriving a
            // property value from FeatureSwitchDefinition or FeatureGuard.
            if (value.HasValue && module.FeatureGuardValues.ContainsKey(method))
                module.FeatureGuardValues[method] = value.Value != 0;
            var body = new BlobBuilder();
            int length = value.HasValue ? 6 : 1;
            body.WriteByte((byte)((length << 2) | 2)); // ECMA-335 tiny method header
            if (value.HasValue)
            {
                body.WriteByte((byte)ILOpCode.Ldc_i4);
                body.WriteInt32(value.Value);
            }
            body.WriteByte((byte)ILOpCode.Ret);
            _bodies.Add(method, metadata.GetOrAddBlob(body));
        }
        var image = new BlobBuilder();
        new MetadataRootBuilder(metadata).Serialize(image, 0, 0);
        _storage = MetadataReaderProvider.FromMetadataImage(image.ToImmutableArray());
    }

    internal MethodBodyBlock? Body(MethodDefinitionHandle method) =>
        _bodies.TryGetValue(method, out var blob)
            ? MethodBodyBlock.Create(_storage!.GetMetadataReader().GetBlobReader(blob)) : null;
}

internal sealed partial class Compilation
{
    private void RegisterSubstitutions(Module module, IReadOnlyList<SubstitutionFile> files)
    {
        // Framework substitutions have separate target and resource policies.
        if (module.IsTargetFramework || module.AssemblyName == "System.Private.CoreLib") return;
        BodySubstitutions? substitutions = null;
        foreach (var resource in ResourceStrings.Locate(module.PE, module.Reader))
        {
            if (!resource.Name.StartsWith("ILLink.", StringComparison.Ordinal)
                || !resource.Name.EndsWith(".xml", StringComparison.Ordinal)) continue;
            substitutions ??= new();
            substitutions.RemovedResources.Add(resource.Name);
            if (resource.Name != "ILLink.Substitutions.xml") continue;
            string origin = module.AssemblyName + ":" + resource.Name;
            var reader = resource.Reader;
            var root = SubstitutionFile.Parse(origin, reader.ReadBytes(resource.Length));
            substitutions.Apply(module, root, origin, _featureSwitches, embedded: true);
        }
        foreach (var file in files)
        {
            substitutions ??= new();
            substitutions.Apply(module, file.Root, file.FileName, _featureSwitches, embedded: false);
        }
        if (substitutions == null) return;
        if (substitutions.RemovedResources.Count != 0)
            _resourceOmissions.Add(module, substitutions.RemovedResources);
        substitutions.Seal(module);
        module.Substitutions = substitutions;
    }
}
