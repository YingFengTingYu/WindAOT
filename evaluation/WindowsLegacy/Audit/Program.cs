// Read the actual target assemblies, including source generator output.
// Never load the input pack or use the host's framework as a substitute.
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text.Json;

if (args.Length is < 2 or > 3)
{
    Console.Error.WriteLine("ManagedImports <pack> <output.jsonl> [WindAOT tool directory]");
    return 2;
}

string root = Path.GetFullPath(args[0]);
using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "windaot-runtime.json")));
var files = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
void Include(string path, string rid)
{
    if (!files.TryGetValue(path, out var rids)) files[path] = rids = [];
    if (!rids.Contains(rid)) rids.Add(rid);
}

foreach (var target in manifest.RootElement.GetProperty("targets").EnumerateObject())
{
    if (!target.Name.StartsWith("win-", StringComparison.Ordinal)) continue;
    var core = Path.Combine(root, "targets", target.Name, "System.Private.CoreLib.dll");
    using (var data = File.OpenRead(core))
        if (Convert.ToHexStringLower(SHA256.HashData(data)) != target.Value.GetProperty("coreLib").GetString())
            throw new InvalidDataException(core);
    Include(core, target.Name);
    foreach (var layer in target.Value.GetProperty("layers").EnumerateArray())
    {
        var path = Path.Combine(root, "layers", layer.GetString()!);
        var assemblies = Directory.GetFiles(path, "*.dll", SearchOption.AllDirectories);
        if (assemblies.Length == 0) throw new InvalidDataException(path);
        foreach (var assembly in assemblies) Include(assembly, target.Name);
    }
}
if (files.Count == 0) throw new InvalidDataException("No Windows target");
if (args.Length == 3)
    foreach (string shim in new[] { "DnBrotli", "DnHttp", "DnSecurity", "DnZlib", "DnZstd", "Dn2Cpp.Runtime" })
        Include(Path.GetFullPath(Path.Combine(args[2], shim + ".dll")), "adapter");

using var output = new StreamWriter(args[1]);
foreach (var (file, targets) in files)
{
    using var input = File.OpenRead(file);
    string hash = Convert.ToHexStringLower(SHA256.HashData(input));
    input.Position = 0;
    using var pe = new PEReader(input);
    var reader = pe.GetMetadataReader();
    var scan = new Scanner(pe, reader);
    scan.Read();
    var summary = new
    {
        assembly = reader.GetString(reader.GetAssemblyDefinition().Name),
        targets, sha256 = hash,
        methods = reader.MethodDefinitions.Count,
        bodies = scan.Bodies,
        imports = scan.Imports,
        lookups = scan.Lookups
    };
    output.WriteLine(JsonSerializer.Serialize(summary));
}
Console.WriteLine($"Scanned {files.Count} Windows assemblies and adapters");
return 0;
