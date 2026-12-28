using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;
using WindAOT.ILC;
using SRME = System.Reflection.Metadata.Ecma335.MetadataTokens;

namespace Dn2Cpp;

internal sealed partial class IlcScanGraph
{
    internal bool InProcess { get; }

    private IlcScanGraph(string os, string arch, IReadOnlyDictionary<string, bool> features,
        int marked, string? rootsHash)
    {
        TargetOS = os;
        TargetArchitecture = arch;
        Features = new Dictionary<string, bool>(features, StringComparer.Ordinal);
        BackendRootsSha256 = rootsHash;
        NodeCount = marked;
        Tracking = "marked";
        InProcess = true;
    }

    internal readonly record struct LiveInput(string Name, Guid Mvid, string Hash, int Length);

    // A single-use receiver. Only types from the shared contract, strings and
    // primitive values outlive the scanner's collectible AssemblyLoadContext.
    internal sealed class Receiver(IEnumerable<LiveInput> images, IEnumerable<string> references) : IScanReceiver
    {
        private readonly Dictionary<Guid, LiveInput> _inputs = images.ToDictionary(i => i.Mvid);
        private readonly Dictionary<PEReader, (MetadataReader Reader, LiveInput Input)> _readers =
            new(ReferenceEqualityComparer.Instance);
        private IlcScanGraph? _result;
        private bool _complete;
        private int _lastNode = -1;

        public void Begin(string targetOS, string targetArchitecture, IReadOnlyDictionary<string, bool> features,
            int markedCount, string? backendRootsSha256)
        {
            if (_result != null || markedCount <= 0 || _inputs.Count == 0)
                throw new InvalidDataException("Invalid ILC scan invocation.");
            _result = new IlcScanGraph(targetOS, targetArchitecture, features, markedCount, backendRootsSha256);
            foreach (var image in _inputs.Values)
            {
                _result._apps.Add(image.Mvid, new Index(image.Hash));
                _result._managedInputs.Add(image.Name);
            }
            _result._managedInputs.UnionWith(references);
        }

        public ModuleUse UseModule(PEReader image)
        {
            if (_result is null || _complete) throw new InvalidOperationException("No active ILC scan.");
            var reader = image.GetMetadataReader();
            var mvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
            if (!_inputs.TryGetValue(mvid, out var input)) return ModuleUse.Ignore;
            // An ILC PE image can have extra page padding beyond the on-disk file.
            if (!reader.IsAssembly || !reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, input.Name)
                || !image.IsEntireImageAvailable || image.GetEntireImage().Length < input.Length
                || !Convert.ToHexString(SHA256.HashData(image.GetEntireImage().GetContent(0, input.Length).AsSpan()))
                    .Equals(input.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"The ILC image of {input.Name} differs from the selected input.");
            _readers.Add(image, (reader, input));
            return ModuleUse.Application;
        }

        public void Accept(PEReader image, in ScanNode selected)
        {
            if (_result is not { } graph || _complete || !_readers.TryGetValue(image, out var module)
                || selected.Id <= _lastNode || selected.Id >= graph.NodeCount || selected.Token == 0
                || !MatchesTable(selected.Role, selected.Token >> 24))
                throw new InvalidDataException($"Invalid live ILC node {selected.Id}.");
            _lastNode = selected.Id;
            var md = module.Reader;
            var input = module.Input;
            var member = SRME.EntityHandle(selected.Token);
            string name = "", signature = "", header = "";
            int arity = 0;
            TypeDefinitionHandle definition = default;
            switch (member.Kind)
            {
                case HandleKind.MethodDefinition:
                    var method = md.GetMethodDefinition((MethodDefinitionHandle)member);
                    definition = method.GetDeclaringType();
                    name = md.GetString(method.Name);
                    arity = method.GetGenericParameters().Count;
                    if (selected.Flags.Contains("scan-exception=", StringComparison.Ordinal))
                    {
                        var sig = method.DecodeSignature(RawSignatureProvider.Definition, null);
                        signature = sig.ReturnType + "(" + string.Join(",", sig.ParameterTypes) + ")";
                        header = "0x" + md.GetBlobReader(method.Signature).ReadByte().ToString("x2");
                    }
                    break;
                case HandleKind.FieldDefinition:
                    var field = md.GetFieldDefinition((FieldDefinitionHandle)member);
                    definition = field.GetDeclaringType();
                    name = md.GetString(field.Name);
                    break;
                case HandleKind.TypeDefinition: definition = (TypeDefinitionHandle)member; break;
                case HandleKind.PropertyDefinition: name = md.GetString(md.GetPropertyDefinition((PropertyDefinitionHandle)member).Name); break;
                case HandleKind.EventDefinition: name = md.GetString(md.GetEventDefinition((EventDefinitionHandle)member).Name); break;
            }
            var declaring = selected.Owner;
            if (!definition.IsNil && declaring?.Form == TypeForm.Definition &&
                (declaring.Mvid != input.Mvid || declaring.Token != SRME.GetToken(definition)))
                throw new InvalidDataException($"ILC owner mismatch at {input.Name}!{selected.Token:x8}.");
            string owner = declaring is null ? "" : Display(declaring);
            var node = new Node(selected.Id, selected.Role, selected.Kind, input.Name, input.Mvid, selected.Token,
                declaring?.Definition ?? "", owner, name, Arguments(selected.Arguments), signature, selected.Flags,
                header, arity) { Live = selected };
            var index = graph._apps[input.Mvid];
            index.Nodes.Add(node);
            index.Roles.Add((node.Token, node.Role));
            graph.IndexedCount++;
        }

        private readonly Dictionary<ScanType, string> _names = new(ReferenceEqualityComparer.Instance);
        private string Arguments(ScanType[] args) => args.Length == 0 ? "" : string.Join(",", args.Select(Display));

        private string Display(ScanType type)
        {
            if (_names.TryGetValue(type, out var name)) return name;
            name = type.Form switch
            {
                TypeForm.Definition or TypeForm.Canon or TypeForm.UniversalCanon =>
                    "[" + type.Assembly + "]" + type.Definition +
                        (type.Arguments.Length == 0 ? "" : "[" + Arguments(type.Arguments) + "]"),
                TypeForm.SzArray => Display(type.Arguments[0]) + "[]",
                TypeForm.MdArray => Display(type.Arguments[0]) +
                    (type.RankOrIndex == 1 ? "[*]" : "[" + new string(',', type.RankOrIndex - 1) + "]"),
                TypeForm.ByRef => Display(type.Arguments[0]) + "&",
                TypeForm.Pointer => Display(type.Arguments[0]) + "*",
                TypeForm.MethodParameter => "!!" + type.RankOrIndex,
                TypeForm.TypeParameter => "!" + type.RankOrIndex,
                _ => "[<synthetic>]"
            };
            _names.Add(type, name);
            return name;
        }

        public void End()
        {
            if (_complete || _result == null || _result.IndexedCount == 0)
                throw new InvalidDataException("Incomplete live ILC scan.");
            _readers.Clear();
            _names.Clear();
            _complete = true;
        }

        internal IlcScanGraph Complete(string? capture, string? expectedRoots)
        {
            if (!_complete || _result is not { } graph ||
                !string.Equals(expectedRoots, graph.BackendRootsSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Incomplete or mismatched ILC scan.");
            if (capture != null)
            {
                // Diagnostic dumps include condition and root pseudo-nodes.
                // Only read the small receipt here, never re-import their TSVs.
                using var file = File.OpenRead(Path.Combine(capture, "scan.json"));
                using var json = JsonDocument.Parse(file);
                var manifest = json.RootElement;
                var files = manifest.GetProperty("files");
                graph.Tracking = manifest.GetProperty("tracking").GetString()!;
                graph.EdgeCount = files.GetProperty("scan.edges.tsv").GetProperty("rows").GetInt64();
                graph.RootCount = files.GetProperty("scan.roots.tsv").GetProperty("rows").GetInt32();
                graph.NodeCount = files.GetProperty("scan.ids.tsv").GetProperty("rows").GetInt32();
            }
            return graph;
        }
    }
}
