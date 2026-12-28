using System.Text.Json;

namespace WindAOT;

internal static class Inspection
{
    private sealed record Module(string Name, string Version, string Mvid, string[] References)
    {
        public int SuccessfulBodies { get; set; }
        public int BodiesWithIL { get; set; }
        public int RuntimeTypes { get; set; }
    }

    // The full reference graph can contain hundreds of thousands of bodies.
    // Stream the tables without keeping the transpilations alive a second time.
    internal static void Write(string folder, Inputs inputs, Arguments options, bool passed,
        IReadOnlyDictionary<string, string> counts)
    {
        IEnumerable<string[]> Rows(string name) =>
            File.ReadLines(Path.Combine(folder, "s0-" + name + ".tsv")).Skip(1).Select(line => line.Split('\t'));
        var modules = Rows("assemblies")
            .Select(r => new Module(r[0], r[1], r[2], r[3].Split(',', StringSplitOptions.RemoveEmptyEntries)))
            .ToDictionary(m => m.Name, StringComparer.Ordinal);
        foreach (var row in Rows("bodies"))
        {
            var module = modules[row[0]];
            module.SuccessfulBodies++;
            if (row[4] == "1") module.BodiesWithIL++;
        }
        foreach (var row in Rows("runtime-types")) modules[row[0]].RuntimeTypes++;
        var calls = new Dictionary<(string Kind, string Owner, string Member), int>();
        foreach (var row in Rows("boundaries"))
        {
            var key = (row[0], row[1], row[2]);
            calls[key] = calls.GetValueOrDefault(key) + 1;
        }
        var boundaryCounts = calls.Keys.GroupBy(k => k.Kind)
            .OrderBy(g => g.Key, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count());
        var defaults = calls.Where(pair => pair.Key.Kind == "bounded-default")
            .OrderBy(pair => pair.Key.Owner, StringComparer.Ordinal).ThenBy(pair => pair.Key.Member, StringComparer.Ordinal)
            .Select(pair => new { pair.Key.Owner, pair.Key.Member, CallerCount = pair.Value }).ToArray();
        string nativeImports = Path.Combine(folder, "s0-bounded-imports.tsv");
        var imports = (File.Exists(nativeImports) ? File.ReadLines(nativeImports) : Enumerable.Empty<string>())
            .Where(line => line.Length != 0).Select(line => line.Split('\t'))
            .Select(r => new { Library = r[0], Symbol = r[1], Caller = r[2], Behavior = r[3] }).ToArray();
        string reflection = Path.Combine(folder, "reflection-unrecognized.tsv");
        var dependencies = File.ReadLines(Path.Combine(folder, "s0-dependencies.tsv"))
            .Select(line => line.Split('\t')).ToDictionary(row => row[0], row => long.Parse(row[1]));
        var document = new
        {
            Schema = 1, Tool = Program.Version, Framework = Environment.Version.ToString(),
            options.Platform, options.Target, ILDiet = options.Trim, options.ReflectionRoots,
            ReflectionTrimLevel = options.ReflectionPolicy.ToString().ToLowerInvariant(),
            options.CompactConsole, options.CompactTypeof,
            options.InvariantGlobalization, options.PredefinedCulturesOnly,
            options.InvariantGlobalizationSource, options.PredefinedCulturesOnlySource,
            PassedStaticAnalysis = passed, Measurement = counts, Dependencies = dependencies,
            Inputs = inputs.Libraries.Prepend(inputs.Main).Select(m => new { m.Name, m.Mvid, m.Sha256 }),
            Modules = modules.Values.OrderBy(m => m.Name, StringComparer.Ordinal),
            DistinctBoundaries = boundaryCounts, DefaultReturns = defaults, BoundedImports = imports,
            UnrecognizedReflectionSites = File.Exists(reflection) ? (int?)File.ReadLines(reflection).Count() : null
        };
        using var stream = File.Create(Path.Combine(folder, "summary.json"));
        JsonSerializer.Serialize(stream, document, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        });
    }
}
