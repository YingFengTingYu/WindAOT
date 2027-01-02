using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using Dn2Cpp;
using WindAOT;

// Inventory the selected IL, including methods removed by trimming or handled
// by an intrinsic. Only ValidateApplePal knows which exports an app requires.
internal static class AppleImports
{
    private static readonly string[] Modules =
    [
        "libSystem.Native", "libSystem.Globalization.Native",
        "libSystem.Net.Security.Native", "libSystem.Security.Cryptography.Native.Apple"
    ];

    internal static void Report(string root)
    {
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(root, "windaot-runtime.json")));
        bool external = manifest.RootElement.GetProperty("format").GetString() == RuntimePack.ExternalFormat;
        var reports = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var target in manifest.RootElement.GetProperty("targets").EnumerateObject())
        {
            if (AppleTarget.SystemFor(target.Name.Split('-')[0]) == null) continue;
            var profile = RuntimePack.ExternalProfile(target.Name);
            var pack = RuntimePack.ResolveTarget(profile, root, external: external);
            reports.Add(target.Name, Inspect(pack, profile));
            pack.Verify();
        }
        if (reports.Count == 0) throw new InvalidDataException("No Apple targets in bundle.");
        Console.WriteLine(JsonSerializer.Serialize(reports, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        }));
    }

    private static object Inspect(RuntimePack pack, TargetProfile profile)
    {
        var imports = Modules.ToDictionary(m => m, _ =>
            new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal), StringComparer.Ordinal);
        foreach (var (assembly, path) in pack.Assemblies)
        {
            using var pe = new PEReader(File.OpenRead(path));
            var reader = pe.GetMetadataReader();
            foreach (var handle in reader.MethodDefinitions)
            {
                var method = reader.GetMethodDefinition(handle);
                if ((method.Attributes & MethodAttributes.PinvokeImpl) == 0) continue;
                var import = method.GetImport();
                if (import.Module.IsNil) continue;
                string module = reader.GetString(reader.GetModuleReference(import.Module).Name);
                if (!module.StartsWith("lib", StringComparison.Ordinal)) module = "lib" + module;
                if (!imports.TryGetValue(module, out var entries)) continue;
                string symbol = reader.GetString(import.Name);
                if (!entries.TryGetValue(symbol, out var owners))
                    entries.Add(symbol, owners = new(StringComparer.Ordinal));
                owners.Add(assembly);
            }
        }

        var modules = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (var (module, entries) in imports)
        {
            string? archive = pack.NativeLibraries.SingleOrDefault(p => Path.GetFileName(p) == module + ".a");
            var pal = archive == null ? null : ApplePackPal.Read(File.ReadAllBytes(archive), archive, profile);
            var missing = entries.Where(e => pal?.Symbols.Contains(e.Key) != true).ToArray();
            modules.Add(module, new
            {
                sha256 = archive == null ? null : pack.AssetHash(archive),
                minimum = pal?.Minimum.ToString(),
                declared = entries.Count,
                matched = entries.Count - missing.Length,
                missing = missing.ToDictionary(e => e.Key, e => e.Value, StringComparer.Ordinal)
            });
        }
        return new
        {
            pack.Origin, pack.ManifestSha256, pack.ManagedSha256, pack.CoreLibSha256,
            assemblies = pack.Assemblies.Count, modules
        };
    }
}
