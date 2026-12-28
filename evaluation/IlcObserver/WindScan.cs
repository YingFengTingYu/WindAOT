// Built only in the host-side .NET 11 ILC observer. The actual node set
// comes from ILScanner.Scan, before RyuJIT sees the results.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection.Metadata.Ecma335;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ILCompiler.DependencyAnalysis;
using ILCompiler.DependencyAnalysisFramework;
using Node = ILCompiler.DependencyAnalysisFramework.DependencyNodeCore<ILCompiler.DependencyAnalysis.NodeFactory>;

namespace ILCompiler;

public sealed partial class WindScan
{
    private readonly string _directory;
    private readonly string _os, _architecture;
    private readonly bool _all;
    private readonly SortedDictionary<string, bool> _paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly string[] _inputs;
    private readonly Dictionary<string, Satellite> _satellites = new(StringComparer.OrdinalIgnoreCase);
    private readonly SortedDictionary<string, bool> _features;

    public WindScan(string directory, string os, string architecture, bool all, Dictionary<string, bool> features,
        IReadOnlyDictionary<string, string> inputs, IReadOnlyDictionary<string, string> references,
        IEnumerable<string> satellites)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = Path.GetFullPath(directory);
        if (Path.Exists(_directory))
            throw new IOException($"Choose a new scan directory: {_directory}");
        _os = os;
        _architecture = architecture;
        _all = all;
        _features = new(features, StringComparer.Ordinal);
        foreach (string path in references.Values)
            _paths[Path.GetFullPath(path)] = false;
        foreach (string path in inputs.Values)
            _paths[Path.GetFullPath(path)] = true;
        _inputs = DescribeInputs();
        foreach (string satellite in satellites)
        {
            string path = Path.GetFullPath(satellite);
            if (!_satellites.ContainsKey(path))
                _satellites.Add(path, Satellite.Read(path));
        }
    }

    private string _rootFileHash;

    // Supplying explicit definitions and instantiations lets the portable backend
    // describe its own entry points without running a second reachability walk.
    // The official rooting service owns dispatch, dependencies and canon policy.
    public ICompilationRootProvider AdditionalRoots(CompilerTypeSystemContext context, string path, bool reflection)
    {
        byte[] file = File.ReadAllBytes(path);
        _rootFileHash = Convert.ToHexString(SHA256.HashData(file));
        using var source = new StringReader(new UTF8Encoding(false, true).GetString(file));
        const string common = "assembly\tmvid\tsha256\ttoken\trole\treason";
        int width = source.ReadLine() switch
        {
            common => 6,
            common + "\towner\targuments" => 8,
            _ => throw new InvalidDataException("Invalid backend root header.")
        };
        var resolver = new RootResolver(context, _inputs);
        var roots = new List<Action<IRootingServiceProvider>>();
        var seen = new HashSet<(string Assembly, string Token, string Role, string Owner, string Arguments)>();
        int line = 1;
        while (source.ReadLine() is string row)
        {
            line++;
            var cols = row.Split('\t');
            if (cols.Length != width || cols[5].Length is 0 or > 96
                || cols[5].Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '-' or '_'))
                || !int.TryParse(cols[3], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int token)
                || token.ToString("x8", CultureInfo.InvariantCulture) != cols[3]
                || width == 8 && (cols[6].Length == 0 || token >> 24 != 6 && cols[7].Length != 0)
                || !seen.Add((cols[0], cols[3], cols[4], width == 8 ? cols[6] : "", width == 8 ? cols[7] : "")))
                throw new InvalidDataException($"Invalid or duplicate backend root on line {line}.");

            var module = resolver.Module(cols[0], line, cols[1], cols[2]);
            var md = module.MetadataReader;
            string role = cols[4];
            string reason = $"WindAOT {cols[5]} {role} {cols[0]}!{cols[3]}";
            if (width == 8)
                reason += $" owner={cols[6]} arguments={cols[7]}";
            if (role.StartsWith("reflectable-", StringComparison.Ordinal) && !reflection)
                throw new InvalidDataException("Reflection roots require NativeAOT reflection metadata.");
            int rid = token & 0x00ffffff;
            if (rid > 0 && token >> 24 == 6 && rid <= md.MethodDefinitions.Count
                && role is "body" or "reflectable-method")
            {
                var method = resolver.Method(module.GetMethod(MetadataTokens.MethodDefinitionHandle(rid)), cols, line);
                if (role == "body" && (method.IsAbstract || method.IsInternalCall))
                    throw new InvalidDataException($"Expected a closed, supported method on line {line}.");
                LibraryRootProvider.CheckCanGenerateMethod(method);
                if (role == "body")
                    roots.Add(provider => provider.AddCompilationRoot(method, reason));
                else
                    roots.Add(provider => provider.AddReflectionRoot(method, reason));
            }
            else if (rid > 0 && token >> 24 == 2 && rid <= md.TypeDefinitions.Count
                && role is "constructed" or "reflectable-type")
            {
                var type = resolver.Owner(module.GetType(MetadataTokens.TypeDefinitionHandle(rid)), cols, line);
                if (type.IsModuleType
                    || role == "constructed" && (type.IsInterface || type.IsAbstract))
                    throw new InvalidDataException($"Expected a closed, supported type on line {line}.");
                if (role == "constructed")
                    roots.Add(provider => provider.AddCompilationRoot(type, reason));
                else
                    roots.Add(provider => provider.AddReflectionRoot(type, reason));
            }
            else if (rid > 0 && token >> 24 == 4 && rid <= md.FieldDefinitions.Count && role == "reflectable-field")
            {
                var field = resolver.Field(module.GetField(MetadataTokens.FieldDefinitionHandle(rid)), cols, line);
                roots.Add(provider => RootingHelpers.RootField(provider, field, reason));
            }
            else
                throw new InvalidDataException($"Invalid backend token or role on line {line}.");
        }
        if (roots.Count == 0)
            throw new InvalidDataException("Empty backend root file.");
        return new GenericRootProvider<List<Action<IRootingServiceProvider>>>(roots,
            static (actions, provider) => { foreach (var action in actions) action(provider); });
    }


    private string[] DescribeInputs()
    {
        var result = new List<string>(_paths.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (path, isInput) in _paths)
        {
            using var stream = File.OpenRead(path);
            string hash = Convert.ToHexString(SHA256.HashData(stream));
            stream.Position = 0;
            using var pe = new PEReader(stream);
            // SDK -r wildcards can also include native support DLLs.
            if (!isInput && !pe.HasMetadata) continue;
            var md = pe.GetMetadataReader();
            string assembly = md.GetString(md.GetAssemblyDefinition().Name);
            if (!seen.Add(assembly))
                throw new InvalidDataException($"Duplicate scan input identity: {assembly}");
            var mvid = md.GetGuid(md.GetModuleDefinition().Mvid).ToString("D");
            result.Add(string.Join('\t', NodeIdentities.Escape(assembly), mvid, hash, isInput ? "input" : "reference"));
        }
        result.Sort(StringComparer.Ordinal);
        return result.ToArray();
    }

    // ILC loads satellites through GetMetadataOnlyModuleFromPath. They
    // bypass the normal simple-name binder and never become backend roots.
    private sealed record Satellite(string Assembly, Guid Mvid, string Culture, string Hash, int Length)
    {
        public static Satellite Read(string path)
        {
            using var file = File.OpenRead(path);
            string hash = Convert.ToHexString(SHA256.HashData(file));
            file.Position = 0;
            using var pe = new PEReader(file);
            var md = pe.GetMetadataReader();
            var definition = md.GetAssemblyDefinition();
            string name = md.GetString(definition.Name);
            string culture = md.GetString(definition.Culture);
            if (!name.EndsWith(".resources", StringComparison.Ordinal)
                || name != Path.GetFileNameWithoutExtension(path) || culture.Length == 0)
                throw new InvalidDataException($"Invalid satellite identity: {name}.");
            return new(name, md.GetGuid(md.GetModuleDefinition().Mvid), culture, hash, checked((int)file.Length));
        }
    }

    private string[] CompleteInputs(IEnumerable<Internal.TypeSystem.Ecma.EcmaModule> modules)
    {
        var byIdentity = new Dictionary<(string Assembly, Guid Mvid), Satellite>();
        foreach (var (path, before) in _satellites)
        {
            if (Satellite.Read(path) != before)
                throw new InvalidDataException("A satellite changed during IL scanning.");
            var key = (before.Assembly, before.Mvid);
            if (!byIdentity.TryAdd(key, before) && byIdentity[key] != before)
                throw new InvalidDataException($"Conflicting satellite identity for {before.Assembly}.");
        }
        var inputs = new List<string>(_inputs);
        var known = new HashSet<(string, Guid)>();
        foreach (string row in _inputs)
        {
            string[] parts = row.Split('\t');
            known.Add((parts[0], Guid.Parse(parts[1])));
        }

        foreach (var module in modules)
        {
            var md = module.MetadataReader;
            var definition = md.GetAssemblyDefinition();
            string name = md.GetString(definition.Name);
            Guid mvid = md.GetGuid(md.GetModuleDefinition().Mvid);
            string assembly = NodeIdentities.Escape(name);
            if (!known.Add((assembly, mvid)))
                continue;
            if (!byIdentity.TryGetValue((name, mvid), out var satellite)
                || md.GetString(definition.Culture) != satellite.Culture)
                throw new InvalidDataException($"Unregistered scanner module: {name} {mvid:D}.");

            // The PEReader can map a page-rounded view. Hash the exact
            // input length, not any padding after the original file bytes.
            var image = module.PEReader.GetEntireImage().GetContent(0, satellite.Length);
            if (Convert.ToHexString(SHA256.HashData(image.AsSpan())) != satellite.Hash)
                throw new InvalidDataException($"Loaded satellite does not match its input: {name} {mvid:D}.");
            inputs.Add($"{assembly}\t{mvid:D}\t{satellite.Hash}\tsatellite");
        }
        inputs.Sort(StringComparer.Ordinal);
        return inputs.ToArray();
    }

    internal void Write(DependencyAnalyzerBase<NodeFactory> graph, NodeFactory factory)
    {
        Directory.CreateDirectory(_directory);
        var files = new Dictionary<string, object>(StringComparer.Ordinal);
        StreamWriter Open(string name) => NodeIdentities.Create(Path.Combine(_directory, name));
        void Record(string name, int rows)
        {
            using var stream = File.OpenRead(Path.Combine(_directory, name));
            files.Add(name, new { rows, sha256 = Convert.ToHexString(SHA256.HashData(stream)) });
        }

        ScanVisitor scan;
        using (var ids = Open("scan.ids.tsv"))
        using (var roots = Open("scan.roots.tsv"))
        using (var edges = Open("scan.edges.tsv"))
        {
            scan = new ScanVisitor(factory, ids, roots, edges);
            graph.VisitLogNodes(scan);
            graph.VisitLogEdges(scan);
        }
        if (!_inputs.SequenceEqual(DescribeInputs()))
            throw new InvalidDataException("ILC input changed during analysis.");
        var resolved = CompleteInputs(scan.Modules);
        using (var inputs = Open("scan.inputs.tsv"))
        {
            inputs.WriteLine("assembly\tmvid\tsha256\trole");
            foreach (string row in resolved) inputs.WriteLine(row);
        }
        Record("scan.inputs.tsv", resolved.Length);
        Record("scan.ids.tsv", scan.NodeCount);
        Record("scan.roots.tsv", scan.RootCount);
        Record("scan.edges.tsv", scan.EdgeCount);
        // Presence of this last file identifies a complete export. No object
        // file, final invoke map, or later machine-code liveness is implied.
        using var manifest = Open("scan.json");
        manifest.WriteLine(JsonSerializer.Serialize(new
        {
            schema = 1, stage = "scan", runtime = "ee358105ac01d75539f3b08a5afd8230664af4ff",
            tracking = _all ? "all" : "first", targetOS = _os, targetArchitecture = _architecture,
            features = _features, backendRootsSha256 = _rootFileHash, files
        }, new JsonSerializerOptions { WriteIndented = true }));
    }

    // Resolve edges by object identity, never by display text or hash.
    // The first-mark strategy exposes the actual reason for each first mark.
    // Joint conditions use two source IDs, keeping both dependencies explicit.
    private sealed class ScanVisitor : IDependencyAnalyzerLogNodeVisitor<NodeFactory>, IDependencyAnalyzerLogEdgeVisitor<NodeFactory>
    {
        private readonly NodeIdentities _ids;
        private readonly TextWriter _roots, _edges;
        private readonly Dictionary<Node, int> _nodes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, int> _rootIds = new(StringComparer.Ordinal);
        public int NodeCount => _ids.Next;
        public int RootCount => _rootIds.Count;
        public IEnumerable<Internal.TypeSystem.Ecma.EcmaModule> Modules => _ids.Modules;
        public int EdgeCount { get; private set; }

        public ScanVisitor(NodeFactory factory, TextWriter ids, TextWriter roots, TextWriter edges)
        {
            _ids = new NodeIdentities(factory, ids, false);
            _roots = roots;
            _edges = edges;
            _roots.WriteLine("id\treason");
            _edges.WriteLine("source\tsource2\ttarget\treason");
        }

        public void VisitNode(Node node)
        {
            _nodes.Add(node, NodeCount);
            _ids.VisitNode(node);
        }

        public void VisitCombinedNode(Tuple<Node, Node> condition) => _ids.VisitCombinedNode(condition);

        public void VisitRootNode(string reason)
        {
            _rootIds.Add(reason, NodeCount);
            _roots.WriteLine($"{NodeCount}\t{NodeIdentities.Escape(reason)}");
            _ids.VisitRootNode(reason);
        }

        public void VisitEdge(Node source, Node target, string reason) => Edge(_nodes[source], null, target, reason);
        public void VisitEdge(string root, Node target) => Edge(_rootIds[root], null, target, root);
        public void VisitEdge(Node source, Node other, Node target, string reason) => Edge(_nodes[source], _nodes[other], target, reason);

        private void Edge(int source, int? other, Node target, string reason)
        {
            _edges.WriteLine($"{source}\t{other}\t{_nodes[target]}\t{NodeIdentities.Escape(reason ?? "")}");
            EdgeCount++;
        }
    }
}
