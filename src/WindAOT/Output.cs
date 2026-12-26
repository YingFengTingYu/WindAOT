using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace WindAOT;

internal sealed record GeneratedFiles(Dictionary<string, string> Text, WindowsResources? Resources, Guid InputModule);

/// <summary>Only replace unmodified generated files. Stage all content before publishing the manifest last.</summary>
internal static class Output
{
    private const string Manifest = "windaot.json";
    private static readonly string[] Products = ["program.cpp", "program.hpp", "wind_rt.hpp", "windaot.h", "windaot_imports.h", "CMakeLists.txt", "DOTNET-LICENSE.txt", WindowsResources.FileName];
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private static string Hash(byte[] bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));

    private static Dictionary<string, string>? Previous(string path)
    {
        if (!File.Exists(path)) return null;
        try
        {
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = json.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                root.TryGetProperty("generator", out var generator) && generator.ToString() == "WindAOT" &&
                root.TryGetProperty("files", out var files) && files.ValueKind == JsonValueKind.Object)
                return files.Deserialize<Dictionary<string, string>>();
        }
        catch (JsonException) { }
        return null;
    }

    // Never take extra output paths from a previous manifest. Only accept
    // filenames with the exact unit_000000.cpp shape produced by the compiler.
    private static bool IsUnit(string name) => name.Length == 15 && name.StartsWith("unit_", StringComparison.Ordinal) &&
        name.EndsWith(".cpp", StringComparison.Ordinal) && name.AsSpan(5, 6).IndexOfAnyExceptInRange('0', '9') < 0;

    internal static Dictionary<string, byte[]> Encode(GeneratedFiles products,
        out Dictionary<string, string> fingerprints)
    {
        var contents = new Dictionary<string, byte[]>();
        fingerprints = new Dictionary<string, string>();
        foreach (string name in Products.Concat(products.Text.Keys.Where(IsUnit).Order(StringComparer.Ordinal)))
        {
            if (name == WindowsResources.FileName && products.Resources != null)
                contents[name] = products.Resources.Data;
            else if (products.Text.TryGetValue(name, out var text))
                contents[name] = Encoding.UTF8.GetBytes(text.ReplaceLineEndings("\n"));
            else continue;
            fingerprints[name] = Hash(contents[name]);
        }
        var manifest = JsonNode.Parse(products.Text[Manifest])!.AsObject();
        manifest["generator"] = "WindAOT";
        manifest["files"] = JsonSerializer.SerializeToNode(fingerprints);
        contents[Manifest] = Encoding.UTF8.GetBytes((manifest.ToJsonString(Options) + "\n").ReplaceLineEndings("\n"));
        return contents;
    }

    internal static void Write(string directory, GeneratedFiles products, bool force)
    {
        string manifestPath = Path.Combine(directory, Manifest);
        var previous = Previous(manifestPath);
        if (!force && previous == null && File.Exists(manifestPath)) throw Conflict(Manifest);
        var contents = Encode(products, out var fingerprints);
        var changes = new List<string>();
        var units = products.Text.Keys.Concat(previous?.Keys.AsEnumerable() ?? []).Where(IsUnit).Distinct().Order(StringComparer.Ordinal);
        foreach (var name in Products.Concat(units))
        {
            string path = Path.Combine(directory, name);
            bool exists = File.Exists(path);
            bool tracked = previous?.ContainsKey(name) == true;
            if (!contents.ContainsKey(name) && (!tracked || !exists)) continue;
            if (Directory.Exists(path)) throw Conflict(path);
            if (exists)
            {
                string hash = Hash(File.ReadAllBytes(path));
                if (fingerprints.GetValueOrDefault(name) == hash) continue;
                if (!force && (!tracked || previous![name] != hash)) throw Conflict(path);
            }
            changes.Add(name);
        }
        if (changes.Count == 0 && File.Exists(manifestPath) &&
            File.ReadAllBytes(manifestPath).AsSpan().SequenceEqual(contents[Manifest])) return;

        changes.Add(Manifest);
        Directory.CreateDirectory(directory);
        string stage = Path.Combine(directory, ".windaot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        List<(string Path, string? Backup)> installed = [];
        try
        {
            foreach (string name in changes)
                if (contents.TryGetValue(name, out var bytes)) File.WriteAllBytes(Path.Combine(stage, name), bytes);
            foreach (string name in changes)
            {
                string path = Path.Combine(directory, name);
                string tmp = Path.Combine(stage, name);
                string? backup = File.Exists(path) ? tmp + ".old" : null;
                if (backup == null) File.Move(tmp, path);
                else if (contents.ContainsKey(name)) File.Replace(tmp, path, backup);
                else File.Move(path, backup);
                installed.Add((path, backup));
            }
        }
        catch
        {
            foreach ((string path, string? backup) in installed.AsEnumerable().Reverse())
            {
                if (backup != null) File.Move(backup, path, true);
                else File.Delete(path);
            }
            throw;
        }
        finally
        {
            // Retain backups if a rollback itself failed.
            foreach (string name in changes) File.Delete(Path.Combine(stage, name));
            if (installed.Count == changes.Count)
                foreach (var item in installed)
                    if (item.Backup != null) File.Delete(item.Backup);
            if (!Directory.EnumerateFileSystemEntries(stage).Any()) Directory.Delete(stage);
        }
    }

    private static Diagnostic Conflict(string name) =>
        new($"Refusing to overwrite '{name}'. Select another output directory or pass --force to replace it.");
}
