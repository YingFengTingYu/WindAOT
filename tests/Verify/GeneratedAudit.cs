using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

// Check the artifacts independently, without loading the original assemblies.
// Match the generator's one-line prototypes, not every use of an mN_ symbol.
internal static class GeneratedAudit
{
    private sealed record Result(string Assembly, Guid Input, string Target, string Platform,
        int Methods, int Declarations, int Definitions, int TranslationUnits, int Files);

    internal static string Inspect(string path)
    {
        var files = new Dictionary<string, Func<Stream>>(StringComparer.Ordinal);
        using var zip = Directory.Exists(path) ? null : ZipFile.OpenRead(path);
        if (zip == null)
        {
            foreach (var file in Directory.EnumerateFiles(path))
                files.Add(Path.GetFileName(file), () => File.OpenRead(file));
        }
        else
        {
            foreach (var entry in zip.Entries)
                if (entry.Name.Length != 0 && !files.TryAdd(entry.FullName, entry.Open))
                    throw new InvalidDataException("Duplicate ZIP entry " + entry.FullName);
        }

        Stream Read(string key) => files.TryGetValue(key, out var stream) ? stream() :
            throw new InvalidDataException("Missing " + key);
        void CheckHash(string key, string expected)
        {
            using var stream = Read(key);
            string hash = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!StringComparer.OrdinalIgnoreCase.Equals(hash, expected))
                throw new InvalidDataException("File hash mismatch for " + key);
        }

        Result Project(string prefix)
        {
            using var data = Read(prefix + "windaot.json");
            using var doc = JsonDocument.Parse(data);
            JsonElement manifest = doc.RootElement;
            if (manifest.GetProperty("schema").GetInt32() != 1 ||
                manifest.GetProperty("standard").GetString() != "c++11" ||
                manifest.GetProperty("interpreter").GetBoolean())
                throw new InvalidDataException("Expected a WindAOT C++11 project.");
            var expected = new HashSet<string>(StringComparer.Ordinal);
            foreach (var method in manifest.GetProperty("methods").EnumerateArray())
                if (!expected.Add(method.GetProperty("symbol").GetString()!))
                    throw new InvalidDataException("Duplicate method symbol in " + prefix + "windaot.json");
            var prototypes = new Dictionary<string, string>(StringComparer.Ordinal);
            var bodies = new Dictionary<string, string>(StringComparer.Ordinal);
            int count = 0, units = 0;
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in manifest.GetProperty("files").EnumerateObject())
            {
                if (file.Name.IndexOfAny(['/', '\\']) >= 0 || !names.Add(file.Name))
                    throw new InvalidDataException("Invalid file in generated manifest: " + file.Name);
                string key = prefix + file.Name;
                CheckHash(key, file.Value.GetString()!);
                count++;
                if (file.Name.EndsWith(".cpp", StringComparison.Ordinal)) units++;
                else if (file.Name != "program.hpp") continue;
                using var reader = new StreamReader(Read(key), Encoding.UTF8);
                while (reader.ReadLine() is { } line)
                {
                    if (!line.StartsWith("WA_API ", StringComparison.Ordinal)) continue;
                    bool declaration = line.EndsWith(");", StringComparison.Ordinal);
                    if (!declaration && !line.EndsWith(") {", StringComparison.Ordinal)) continue;
                    int open = line.IndexOf('(');
                    if (open < 8) continue;
                    int start = line.LastIndexOf(' ', open) + 1;
                    if (open - start < 3 || line[start] != 'm' || !char.IsAsciiDigit(line[start + 1])) continue;
                    string symbol = line[start..open];
                    if (!expected.Contains(symbol)) throw new InvalidDataException("Unexpected method " + symbol + " in " + key);
                    var seen = declaration ? prototypes : bodies;
                    if (!seen.TryAdd(symbol, declaration ? line[..^1] : line[..^2]))
                        throw new InvalidDataException("Duplicate " + (declaration ? "declaration" : "definition") + " of " + symbol);
                }
            }
            if (!names.Contains("program.cpp") || !names.Contains("wind_rt.hpp") ||
                units != manifest.GetProperty("translationUnits").GetInt32())
                throw new InvalidDataException("Incomplete set of translation units.");
            foreach (var symbol in expected)
            {
                if (!prototypes.TryGetValue(symbol, out var declaration))
                    throw new InvalidDataException("Missing declaration for " + symbol);
                if (!bodies.TryGetValue(symbol, out var definition))
                    throw new InvalidDataException("Missing definition for " + symbol);
                if (definition != declaration) throw new InvalidDataException("Signature mismatch for " + symbol);
            }
            return new Result(manifest.GetProperty("assembly").GetString()!,
                manifest.GetProperty("inputModule").GetGuid(),
                manifest.GetProperty("target").GetProperty("name").GetString()!,
                manifest.GetProperty("platform").GetString()!, expected.Count, prototypes.Count, bodies.Count, units, count);
        }

        Result[] results;
        if (zip != null && files.ContainsKey("SHA256SUMS"))
        {
            var remaining = files.Keys.ToHashSet(StringComparer.Ordinal);
            remaining.Remove("SHA256SUMS");
            using (var reader = new StreamReader(Read("SHA256SUMS"), Encoding.UTF8))
            {
                while (reader.ReadLine() is { } line)
                {
                    if (line.Length <= 66 || line[64..66] != "  " || !remaining.Remove(line[66..]))
                        throw new InvalidDataException("Unexpected ZIP hash entry.");
                    CheckHash(line[66..], line[..64]);
                }
            }
            if (remaining.Count != 0 || !files.ContainsKey("CMakeLists.txt") || !files.ContainsKey("BUILD.md"))
                throw new InvalidDataException("Incomplete project ZIP.");
            var x64 = Project("x64/");
            var x86 = Project("x86/");
            if (x64.Target != "x64" || x86.Target != "x86" || x64.Input != x86.Input ||
                x64.Assembly != x86.Assembly || x64.Platform != "windows" || x86.Platform != "windows")
                throw new InvalidDataException("The two Windows projects do not match.");
            results = [x64, x86];
        }
        else results = [Project("")];
        return JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true });
    }
}
