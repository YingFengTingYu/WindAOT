using System.Text.Json;

namespace WindAOT;

// The pack describes where to find assets. Only a reviewed baseline embedded
// in this compiler can authorize their identities. Never trust a hash supplied
// by an unpacked bundle, its file name, or the host's framework version.
internal static class RuntimeBaseline
{
    private static readonly JsonElement Root = Load();
    internal static string Version => Root.GetProperty("version").GetString()!;
    internal static string Tfm => Root.GetProperty("tfm").GetString()!;
    internal static string RuntimeCommit => Root.GetProperty("runtimeCommit").GetString()!;
    internal static string VmrCommit => Root.GetProperty("vmrCommit").GetString()!;
    internal static string Contract => Root.GetProperty("contract").GetString()!;
    internal static JsonElement Package(string id) => Root.GetProperty("packages").GetProperty(id);
    internal static bool HasOfficial(string rid) => !rid.StartsWith("nativeaot.", StringComparison.Ordinal)
        && Root.GetProperty("packages").TryGetProperty(rid, out var entry) && entry.TryGetProperty("coreLib", out _);
    internal static string? OfficialCoreTarget(string digest)
    {
        foreach (var entry in Root.GetProperty("packages").EnumerateObject())
            if (entry.Value.TryGetProperty("coreLib", out var core) &&
                digest.Equals(core.GetString(), StringComparison.OrdinalIgnoreCase)) return entry.Name;
        return null;
    }
    internal static JsonElement Layer(string os) => Root.GetProperty("layers").GetProperty(os);
    private static readonly HashSet<string> Names = new(
        Root.GetProperty("common").EnumerateArray().Concat(Root.GetProperty("platformLibraries").EnumerateArray())
            .Select(x => Path.GetFileNameWithoutExtension(x.GetString()!)), StringComparer.OrdinalIgnoreCase);
    internal static bool IsFrameworkName(string name) => Names.Contains(name);
    internal static bool IsOptionalReference(string name) =>
        Root.GetProperty("optionalReferences").EnumerateArray().Any(x => x.GetString() == name);

    private static JsonElement Load()
    {
        using var stream = typeof(RuntimeBaseline).Assembly.GetManifestResourceStream("WindAOT.Bcl.lock.json")
            ?? throw new InvalidOperationException("Missing embedded WindAOT runtime baseline.");
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        return doc.RootElement.Clone();
    }

    internal static JsonElement Select(JsonElement manifest, string rid)
    {
        if (manifest.GetPropertyCount() != 7 ||
            manifest.GetProperty("format").GetString() != "windaot-runtime-v1" ||
            manifest.GetProperty("version").GetString() != Version ||
            manifest.GetProperty("tfm").GetString() != Tfm ||
            manifest.GetProperty("runtimeCommit").GetString() != RuntimeCommit ||
            manifest.GetProperty("vmrCommit").GetString() != VmrCommit ||
            manifest.GetProperty("contract").GetString() != Contract)
            throw new InvalidDataException($"Expected the locked WindAOT {Version} runtime baseline ({Contract}).");
        var targets = manifest.GetProperty("targets");
        if (!targets.TryGetProperty(rid, out var selected))
            throw new InvalidDataException($"The runtime pack has no target '{rid}'.");
        string? origin = selected.GetProperty("origin").GetString();
        foreach (var entry in targets.EnumerateObject())
        {
            string id = entry.Name;
            var target = entry.Value;
            string? core;
            string?[] layers;
            if (origin == "source" && Root.GetProperty("coreLibs").TryGetProperty(id, out var hash))
            {
                core = hash.GetString();
                string os = id.StartsWith("windaot-experimental-android-", StringComparison.Ordinal)
                    ? "android" : id.Split('-')[0];
                layers = [Layer("common").GetProperty("sha256").GetString(), Layer(os).GetProperty("sha256").GetString()];
            }
            else if (origin == "official" && HasOfficial(id))
            {
                var package = Package(id);
                core = package.GetProperty("coreLib").GetString();
                layers = [package.GetProperty("managed").GetString()];
            }
            else throw new InvalidDataException($"Unknown {origin} target '{id}' in runtime pack.");
            if (target.GetPropertyCount() != 3 || target.GetProperty("origin").GetString() != origin ||
                target.GetProperty("coreLib").GetString() != core ||
                !target.GetProperty("layers").EnumerateArray().Select(x => x.GetString()).SequenceEqual(layers))
                throw new InvalidDataException($"The {id} catalogue disagrees with the locked CoreLib or IL layers.");
        }
        return selected;
    }
}
