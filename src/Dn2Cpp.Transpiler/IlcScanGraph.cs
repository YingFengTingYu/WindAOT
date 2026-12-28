using System.Collections;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Dn2Cpp;

/// <summary>
/// Validated, pre-ILDiet ILC scan. Keep ECMA nodes only for assemblies supplied
/// by the caller. The NativeAOT framework and synthetic backend nodes do not
/// identify methods in the target framework used by the C++ backend.
/// </summary>
internal sealed partial class IlcScanGraph
{
    internal const string RuntimeRevision = "ee358105ac01d75539f3b08a5afd8230664af4ff";

    internal sealed record Node(int Id, string Role, string Kind, string Assembly, Guid Mvid,
        int Token, string Definition, string Owner, string Name, string Arguments, string Signature,
        string Flags, string Header, int Arity)
    {
        internal WindAOT.ILC.ScanNode? Live { get; init; }

        internal bool HasFlag(string flag)
        {
            foreach (var range in Flags.AsSpan().Split(','))
                if (Flags.AsSpan()[range].SequenceEqual(flag))
                    return true;
            return false;
        }
    }

    private sealed class Index(string hash)
    {
        internal readonly string Hash = hash;
        internal readonly List<Node> Nodes = new();
        internal readonly HashSet<(int Token, string Role)> Roles = new();
    }

    private readonly Dictionary<Guid, Index> _apps = new();
    private readonly HashSet<string> _managedInputs = new(StringComparer.OrdinalIgnoreCase);
    internal bool HasManagedInput(string name) => _managedInputs.Contains(name);
    internal string ApplicationHash(Guid mvid) => _apps[mvid].Hash;
    internal IEnumerable<Guid> ApplicationMvids => _apps.Keys;
    internal string? BackendRootsSha256 { get; }
    internal string Tracking { get; private set; }
    internal string TargetOS { get; }
    internal string TargetArchitecture { get; }
    internal IReadOnlyDictionary<string, bool> Features { get; }
    internal int NodeCount { get; private set; }
    internal long EdgeCount { get; private set; }
    internal int RootCount { get; private set; }
    internal int IndexedCount { get; private set; }
    internal bool IsVerifiedApplication(Guid mvid) => _apps.ContainsKey(mvid);
    internal IReadOnlyList<Node> ForAssembly(Guid mvid) =>
        _apps.TryGetValue(mvid, out var app) ? app.Nodes.AsReadOnly() : Array.Empty<Node>();
    internal bool HasRole(Guid mvid, int token, string role) =>
        _apps.TryGetValue(mvid, out var app) && app.Roles.Contains((token, role));

    internal static IlcScanGraph Load(string directory, IEnumerable<string> applicationPaths)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(applicationPaths);
        directory = Path.GetFullPath(directory);
        using var stream = File.OpenRead(Path.Combine(directory, "scan.json"));
        if (stream.Length > 1024 * 1024)
            throw new InvalidDataException("ILC scan manifest is too large.");
        try
        {
            using var json = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
            return new IlcScanGraph(directory, json.RootElement, applicationPaths);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or KeyNotFoundException
            or InvalidOperationException or BadImageFormatException or DecoderFallbackException)
        {
            throw new InvalidDataException("Invalid ILC scan: " + ex.Message, ex);
        }
    }

    private IlcScanGraph(string directory, JsonElement manifest, IEnumerable<string> applicationPaths)
    {
        string Required(string name) => manifest.GetProperty(name).GetString() is { Length: > 0 } value
            ? value : throw new InvalidDataException($"Missing ILC scan value '{name}'.");
        if (manifest.GetProperty("schema").GetInt32() != 1 || Required("stage") != "scan"
            || Required("runtime") != RuntimeRevision)
            throw new InvalidDataException("Expected a .NET 11.0.1 ILC scanner manifest.");
        if (manifest.TryGetProperty("backendRootsSha256", out var rootsDigest)
            && rootsDigest.ValueKind != JsonValueKind.Null)
        {
            if (rootsDigest.GetString() is not { } hash || !IsHash(hash))
                throw new InvalidDataException("Invalid ILC backend roots digest.");
            BackendRootsSha256 = hash.ToUpperInvariant();
        }
        Tracking = Required("tracking");
        if (Tracking is not ("first" or "all"))
            throw new InvalidDataException("Unknown ILC dependency tracking mode.");
        TargetOS = Required("targetOS");
        TargetArchitecture = Required("targetArchitecture");
        var features = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (manifest.TryGetProperty("features", out var switches))
            foreach (var feature in switches.EnumerateObject())
                features.Add(feature.Name, feature.Value.GetBoolean());
        Features = new ReadOnlyDictionary<string, bool>(features);

        var files = manifest.GetProperty("files");
        if (files.EnumerateObject().Count() != 4)
            throw new InvalidDataException("Expected exactly four ILC scan tables.");
        // Never open a path from the manifest. The caller selects all input
        // paths and the four names below are part of the observer contract.
        var inputs = new Dictionary<Guid, Input>();
        Read("scan.inputs.tsv", "assembly\tmvid\tsha256\trole", 4, row =>
        {
            var name = Unescape(row[0]);
            bool satellite = row[3].SequenceEqual("satellite");
            if (name.Length == 0 || !IsHash(row[2]) || row[3] is not ("input" or "reference" or "satellite")
                || (satellite ? !name.EndsWith(".resources", StringComparison.OrdinalIgnoreCase) : !_managedInputs.Add(name))
                || !inputs.TryAdd(Mvid(row[1]), new Input(name, row[2].ToString(), row[3].SequenceEqual("input"), satellite)))
                throw new InvalidDataException("Invalid or duplicate ILC assembly identity.");
        });

        var modules = new Dictionary<Guid, ModuleImage>();
        try
        {
            foreach (string path in applicationPaths)
            {
                using var file = File.OpenRead(path);
                string hash = Convert.ToHexString(SHA256.HashData(file));
                file.Position = 0;
                var pe = new PEReader(file, PEStreamOptions.PrefetchMetadata | PEStreamOptions.LeaveOpen);
                try
                {
                    var reader = pe.GetMetadataReader();
                    var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
                    if (!reader.IsAssembly || !inputs.TryGetValue(mvid, out var input) || input.Satellite
                        || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, input.Name)
                        || !hash.Equals(input.Hash, StringComparison.OrdinalIgnoreCase)
                        || !modules.TryAdd(mvid, new ModuleImage(pe, reader)))
                        throw new InvalidDataException($"Unmatched or duplicate application input '{Path.GetFileName(path)}'.");
                }
                catch
                {
                    pe.Dispose();
                    throw;
                }
            }
            if (!inputs.Values.Any(i => i.Primary) || inputs.Any(i => i.Value.Primary && !modules.ContainsKey(i.Key)))
                throw new InvalidDataException("The original ILC input assemblies must be supplied.");
            foreach (var mvid in modules.Keys)
                _apps.Add(mvid, new Index(inputs[mvid].Hash));

            var roots = new Dictionary<int, string>();
            var pool = new Strings();
            // Keep only bits for the non-application nodes. Conditional edges
            // carry both original sources, bypassing their display-only IDs.
            int size = files.GetProperty("scan.ids.tsv").GetProperty("rows").GetInt32();
            if (size <= 0 || size > new FileInfo(Path.Combine(directory, "scan.ids.tsv")).Length / 80)
                throw new InvalidDataException("Invalid ILC node count.");
            var conditions = new BitArray(size);
            var seen = new BitArray(size);
            Read("scan.ids.tsv", NodeHeader, 16, row =>
            {
                if (Number(row[0]) != NodeCount || !IsHash(row[1]) || row[2].IsEmpty || !row[15].IsEmpty)
                    throw new InvalidDataException($"Invalid scan node at ordinal {NodeCount}.");
                int id = NodeCount++;
                if (row[2] is "root" or "condition")
                {
                    if (!row[3].IsEmpty || !row[4].IsEmpty)
                        throw new InvalidDataException($"Unexpected assembly or role for synthetic node {id}.");
                    if (row[2].SequenceEqual("root")) roots.Add(id, row[1].ToString());
                    else conditions[id] = true;
                }
                if (row[4].IsEmpty)
                {
                    if (!row[5].IsEmpty || !row[6].IsEmpty)
                        throw new InvalidDataException($"Unscoped ILC token at node {id}.");
                    return;
                }
                Guid mvid = Mvid(row[5]);
                if (!inputs.TryGetValue(mvid, out var input) || !Matches(row[4], input.Name))
                    throw new InvalidDataException($"Unknown assembly at ILC node {id}.");
                if (row[6].IsEmpty)
                {
                    if (!row[14].Contains("synthetic", StringComparison.Ordinal))
                        throw new InvalidDataException($"Missing ECMA token at ILC node {id}.");
                    return;
                }
                if (row[6].Length != 8 || !int.TryParse(row[6], NumberStyles.AllowHexSpecifier,
                    CultureInfo.InvariantCulture, out int token) || (token & 0xffffff) == 0
                    || !MatchesTable(row[3], token >> 24))
                    throw new InvalidDataException($"Invalid token or role at ILC node {id}.");
                if (!modules.TryGetValue(mvid, out var module))
                    return;
                var app = _apps[mvid];
                var node = new Node(id, pool.Get(row[3]), pool.Get(row[2]), input.Name, mvid, token, pool.Get(row[7]),
                    pool.Get(row[8]), pool.Get(row[9]), pool.Get(row[11]), pool.Get(row[12]), pool.Get(row[14]),
                    pool.Get(row[13]), row[10].IsEmpty ? 0 : Number(row[10]));
                module.Validate(node);
                app.Nodes.Add(node);
                app.Roles.Add((token, node.Role));
                IndexedCount++;
            });

            Read("scan.roots.tsv", "id\treason", 2, row =>
            {
                int id = Number(row[0]);
                if (!roots.TryGetValue(id, out string? hash) || seen[id] ||
                    !hash.Equals(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Unescape(row[1])))),
                        StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException($"Invalid ILC root {id}.");
                seen[id] = true;
                RootCount++;
            });
            if (RootCount != roots.Count || RootCount == 0)
                throw new InvalidDataException("Incomplete ILC root table.");
            Read("scan.edges.tsv", "source\tsource2\ttarget\treason", 4, row =>
            {
                int first = Number(row[0]), target = Number(row[2]);
                if (!IsReal(first) || !IsReal(target) || roots.ContainsKey(target)
                    || (Tracking == "first" && seen[target]))
                    throw new InvalidDataException($"Invalid ILC edge {first} to {target}.");
                if (!row[1].IsEmpty)
                {
                    int other = Number(row[1]);
                    if (!IsReal(other) || roots.ContainsKey(other) || roots.ContainsKey(first))
                        throw new InvalidDataException($"Invalid conditional dependency for ILC node {target}.");
                }
                seen[target] = true;
                EdgeCount++;
            });
            bool IsReal(int id) => (uint)id < (uint)NodeCount && !conditions[id];
            for (int id = 0; id < NodeCount; id++)
                if (!seen[id] && !conditions[id])
                    throw new InvalidDataException($"Missing dependency for ILC node {id}.");
        }
        finally
        {
            foreach (var image in modules.Values) image.Pe.Dispose();
        }

        void Read(string name, string header, int columns, RowHandler consume)
        {
            var descriptor = files.GetProperty(name);
            int expected = descriptor.GetProperty("rows").GetInt32();
            string hash = descriptor.GetProperty("sha256").GetString() ?? "";
            using var file = File.OpenRead(Path.Combine(directory, name));
            using var digest = SHA256.Create();
            using var stream = new CryptoStream(file, digest, CryptoStreamMode.Read);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false, 65536);
            if (expected < 0 || !IsHash(hash) || reader.ReadLine() != header)
                throw new InvalidDataException($"Invalid ILC table header or manifest: {name}.");
            int count = 0;
            Span<Range> columnsBuffer = stackalloc Range[17];
            while (reader.ReadLine() is { } line)
            {
                if (count++ >= expected || line.AsSpan().Split(columnsBuffer, '\t') != columns)
                    throw new InvalidDataException($"Invalid ILC row in {name} at line {count + 1}.");
                consume(new Row(line, columnsBuffer[..columns]));
            }
            if (count != expected || !hash.Equals(Convert.ToHexString(digest.Hash!), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"ILC scan digest or row count mismatch: {name}.");
        }
    }

    private const string NodeHeader = "id\tlabelHash\tkind\trole\tassembly\tmvid\ttoken\tdefinition\towner\tname\tarity\targuments\tsignature\theader\tflags\tnativeHandle";
    private readonly record struct Input(string Name, string Hash, bool Primary, bool Satellite);
    private readonly ref struct Row
    {
        private readonly string _line;
        private readonly ReadOnlySpan<Range> _ranges;
        internal Row(string line, ReadOnlySpan<Range> ranges)
        {
            _line = line;
            _ranges = ranges;
        }
        internal ReadOnlySpan<char> this[int index] => _line.AsSpan()[_ranges[index]];
    }
    private delegate void RowHandler(Row row);

    private static int Number(ReadOnlySpan<char> value) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int n)
            ? n : throw new InvalidDataException("Expected a nonnegative decimal ILC index.");

    private static Guid Mvid(ReadOnlySpan<char> value) =>
        Guid.TryParseExact(value, "D", out var guid) && guid != Guid.Empty
            ? guid : throw new InvalidDataException("Invalid ILC module MVID.");

    private static bool IsHash(ReadOnlySpan<char> value) =>
        value.Length == 64 && !value.ContainsAnyExcept("0123456789abcdefABCDEF");

    private static bool Matches(ReadOnlySpan<char> encoded, string text) =>
        encoded.Contains('\\') ? Unescape(encoded) == text : encoded.SequenceEqual(text);

    private static string Unescape(ReadOnlySpan<char> value)
    {
        if (!value.Contains('\\')) return value.ToString();
        var sb = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] != '\\') sb.Append(value[i]);
            else if (++i == value.Length) throw new InvalidDataException("Truncated escape in ILC table.");
            else sb.Append(value[i] switch
            {
                '\\' => '\\', 't' => '\t', 'n' => '\n', 'r' => '\r',
                _ => throw new InvalidDataException("Unknown escape in ILC table.")
            });
        }
        return sb.ToString();
    }

    private sealed class Strings
    {
        // Only allocate a new string for the first use of an application name
        // or signature. No permanent String.Intern entries survive a scan.
        private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
        internal string Get(ReadOnlySpan<char> encoded)
        {
            if (encoded.IsEmpty) return "";
            if (encoded.Contains('\\')) encoded = Unescape(encoded);
            if (_values.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(encoded, out var value))
                return value;
            value = encoded.ToString();
            _values.Add(value, value);
            return value;
        }
    }

    private static bool MatchesTable(ReadOnlySpan<char> role, int table) => role switch
    {
        "dictionary-layout" or "generic-helper" => table is 0x02 or 0x06,
        "type" or "constructed" or "type-metadata" or "reflectable-type" or "type-dictionary"
            or "gvm-owner" or "interface-use" or "vtable-slice" or "generic-statics" or "gc-statics"
            or "non-gc-statics" or "thread-statics" => table == 0x02,
        "body" or "shadow" or "method-dictionary" or "method-lookup" or "exact-method-lookup"
            or "method-handle" or "virtual-use" or "gvm-use" or "gvm-implementation" or "dispatch-cell"
            or "method-layout-entry" or "method-metadata" or "reflectable-method" or "method-symbol" => table == 0x06,
        "field-metadata" or "reflectable-field" or "field-not-readonly" or "field-rva" => table == 0x04,
        "parameter-metadata" => table == 0x08,
        "attribute-metadata" => table == 0x0c,
        "event-metadata" => table == 0x14,
        "property-metadata" => table == 0x17,
        _ => false
    };

    private sealed class ModuleImage(PEReader image, MetadataReader reader)
    {
        internal PEReader Pe { get; } = image;
        private readonly Dictionary<TypeDefinitionHandle, string> _names = new();
        private Dictionary<int, TypeDefinitionHandle>? _accessors;

        internal void Validate(Node node)
        {
            if ((node.Token & 0xffffff) > reader.GetTableRowCount((TableIndex)(node.Token >> 24)))
                throw Invalid(node);
            var token = SRME.EntityHandle(node.Token);
            TypeDefinitionHandle owner;
            StringHandle name = default;
            switch (token.Kind)
            {
                case HandleKind.TypeDefinition:
                    owner = (TypeDefinitionHandle)token;
                    break;
                case HandleKind.MethodDefinition:
                    var method = reader.GetMethodDefinition((MethodDefinitionHandle)token);
                    owner = method.GetDeclaringType();
                    name = method.Name;
                    VerifySignature(node, token);
                    if (method.GetGenericParameters().Count != node.Arity ||
                        (method.RelativeVirtualAddress == 0) != node.HasFlag("no-il") ||
                        node.Header.Length != 4 || !node.Header.StartsWith("0x", StringComparison.Ordinal) ||
                        !byte.TryParse(node.Header.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out byte header) ||
                        header != reader.GetBlobReader(method.Signature).ReadByte())
                        throw Invalid(node);
                    break;
                case HandleKind.FieldDefinition:
                    var field = reader.GetFieldDefinition((FieldDefinitionHandle)token);
                    owner = field.GetDeclaringType();
                    name = field.Name;
                    VerifySignature(node, token);
                    break;
                case HandleKind.EventDefinition:
                case HandleKind.PropertyDefinition:
                    _accessors ??= MemberOwners();
                    if (!_accessors.TryGetValue(node.Token, out owner)) throw Invalid(node);
                    name = token.Kind == HandleKind.EventDefinition
                        ? reader.GetEventDefinition((EventDefinitionHandle)token).Name
                        : reader.GetPropertyDefinition((PropertyDefinitionHandle)token).Name;
                    break;
                case HandleKind.Parameter:
                case HandleKind.CustomAttribute:
                    // The observer emits only the module and row for these two tables.
                    if (node.Owner.Length != 0 || node.Name.Length != 0 || node.Definition.Length != 0) throw Invalid(node);
                    return;
                default: throw Invalid(node);
            }
            if (owner.IsNil || !reader.StringComparer.Equals(name, node.Name) || Definition(owner) != node.Definition)
                throw Invalid(node);
            // Runtime-determined owners in ILC dictionary layout nodes can
            // be compiler-generated state-machine substitutions. Their token
            // and declaration have been verified above. They do not name a
            // concrete receiver and never grant execution or reflection.
            if (node.Kind == "WrappedMethodEntryVertexNode" && node.Role == "method-layout-entry"
                && node.Owner.StartsWith("[<synthetic>]", StringComparison.Ordinal))
                return;
            var text = node.Owner.AsSpan();
            if (!text.StartsWith("[", StringComparison.Ordinal) ||
                !text[1..].StartsWith(node.Assembly, StringComparison.Ordinal))
                throw Invalid(node);
            text = text[(node.Assembly.Length + 1)..];
            if (text.IsEmpty || text[0] != ']' || !text[1..].StartsWith(node.Definition, StringComparison.Ordinal))
                throw Invalid(node);
            text = text[(node.Definition.Length + 1)..];
            if (!text.IsEmpty && (text[0] != '[' || text[^1] != ']')) throw Invalid(node);
        }


        // NodeIdentities prints the signature of the typical ECMA definition.
        // A MemberRef may forward through a different assembly, so the scope
        // of an external TypeRef is matched separately from its qualified name.
        // This check is never used to join modules or manufacture a token.
        private readonly Dictionary<int, string> _signatures = new();

        private void VerifySignature(Node node, EntityHandle token)
        {
            if (node.Flags.Contains("signature-error=", StringComparison.Ordinal)) return;
            if (!_signatures.TryGetValue(node.Token, out var pattern))
            {
                var provider = new SignatureShape(this);
                pattern = token.Kind == HandleKind.MethodDefinition
                    ? SignatureShape.Method(reader.GetMethodDefinition((MethodDefinitionHandle)token).DecodeSignature(provider, null))
                    : reader.GetFieldDefinition((FieldDefinitionHandle)token).DecodeSignature(provider, null);
                _signatures.Add(node.Token, pattern);
            }
            ReadOnlySpan<char> actual = node.Signature;
            foreach (char part in pattern)
            {
                if (part == '\0')
                {
                    // Only an emitted assembly qualification can be substituted.
                    int end = actual.IndexOf(']');
                    if (end < 2 || actual[0] != '[' || actual[1..end].Contains('[')) throw Invalid(node);
                    actual = actual[(end + 1)..];
                }
                else
                {
                    if (actual.IsEmpty || actual[0] != part) throw Invalid(node);
                    actual = actual[1..];
                }
            }
            if (!actual.IsEmpty) throw Invalid(node);
        }

        private sealed class SignatureShape(ModuleImage module) : ISignatureTypeProvider<string, object?>
        {
            internal static string Method(MethodSignature<string> signature) =>
                signature.ReturnType + "(" + string.Join(",", signature.ParameterTypes) + ")";
            public string GetTypeFromDefinition(MetadataReader md, TypeDefinitionHandle handle, byte kind) =>
                "[" + md.GetString(md.GetAssemblyDefinition().Name) + "]" + module.Definition(handle);
            public string GetTypeFromReference(MetadataReader md, TypeReferenceHandle handle, byte kind)
            {
                var type = md.GetTypeReference(handle);
                string name = md.GetString(type.Name);
                if (type.ResolutionScope.Kind == HandleKind.TypeReference)
                    return GetTypeFromReference(md, (TypeReferenceHandle)type.ResolutionScope, kind) + "+" + name;
                return "\0" + (type.Namespace.IsNil ? name : md.GetString(type.Namespace) + "." + name);
            }
            public string GetTypeFromSpecification(MetadataReader md, object? context, TypeSpecificationHandle handle, byte kind) =>
                md.GetTypeSpecification(handle).DecodeSignature(this, context);
            public string GetPrimitiveType(PrimitiveTypeCode code) => "[System.Private.CoreLib]System." + code;
            public string GetGenericTypeParameter(object? context, int index) => "!" + index;
            public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
            public string GetGenericInstantiation(string definition, System.Collections.Immutable.ImmutableArray<string> arguments) =>
                definition + "[" + string.Join(",", arguments) + "]";
            public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr:" + Method(signature);
            public string GetArrayType(string element, ArrayShape shape) =>
                element + (shape.Rank == 1 ? "[*]" : "[" + new string(',', shape.Rank - 1) + "]");
            public string GetSZArrayType(string element) => element + "[]";
            public string GetPointerType(string type) => type + "*";
            public string GetByReferenceType(string type) => type + "&";
            public string GetPinnedType(string type) => type;
            public string GetModifiedType(string modifier, string type, bool required) => type;
        }

        private static InvalidDataException Invalid(Node node) => new(
            $"ILC node {node.Id} does not match {node.Assembly} token 0x{node.Token:x8} ({node.Role}).");

        private string Definition(TypeDefinitionHandle handle)
        {
            if (_names.TryGetValue(handle, out var text)) return text;
            var type = reader.GetTypeDefinition(handle);
            string name = reader.GetString(type.Name);
            if (type.GetDeclaringType() is { IsNil: false } parent) name = Definition(parent) + "+" + name;
            else if (!type.Namespace.IsNil) name = reader.GetString(type.Namespace) + "." + name;
            _names.Add(handle, name);
            return name;
        }

        private Dictionary<int, TypeDefinitionHandle> MemberOwners()
        {
            var result = new Dictionary<int, TypeDefinitionHandle>();
            foreach (var handle in reader.TypeDefinitions)
            {
                var type = reader.GetTypeDefinition(handle);
                foreach (var item in type.GetProperties()) result.Add(SRME.GetToken(item), handle);
                foreach (var item in type.GetEvents()) result.Add(SRME.GetToken(item), handle);
            }
            return result;
        }
    }
}
