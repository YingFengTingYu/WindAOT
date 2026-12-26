using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record AtlasSample(string Stage, DateTimeOffset Utc, double ElapsedSeconds, int SpriteLeases,
        int WindImageEntries, int WindImageLeases, int WindAtlasLeases, string[] AtlasPages,
        string[] ResidentAtlasPages, long ResidentAtlasBytes, long? ResidentAtlasBytesDelta,
        int PreloadLeases, string MemoryPressure, ulong? DxgiLocalBytes, ulong? DxgiNonLocalBytes,
        long CpuOwnedSpriteBytes, long CpuCachedAtlasBytes, int RetiredSpriteLeasesSincePreviousSample,
        int RetiredAtlasPagesSincePreviousSample);

    private sealed record AtlasComparison(string Stage, AtlasSample Managed, AtlasSample Native, bool SameLeases);

    private static AtlasComparison[] TestResidency(string work, string host, string dll, string exe)
    {
        string[] stages = ["cold-constructor", "cold-before-first-frame", "intro-mtv", "intro-nitrome",
            "menu-title", "menu-mode", "menu-track", "race-driving", "race-paused", "race-resumed", "menu-return"];
        var json = new JsonSerializerOptions
        {
            RespectRequiredConstructorParameters = true,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        (string Driver, AtlasSample[] Samples) ReadSamples(bool managed)
        {
            string side = managed ? "managed" : "native";
            string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{side} {Guid.NewGuid():N}")).FullName;
            var result = Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                managed ? [dll, "--verify-released"] : ["--verify-released"],
                new() { ["TEMP"] = temp, ["TMP"] = temp }, expected: null, timeout: 90_000);
            File.WriteAllText(Path.Combine(work, "logs", $"{side}-residency.log"), result.Output + result.Error);
            string[] lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (result.Exit != 0 || result.Error != "" || lines.Length != stages.Length + 1)
                throw new InvalidDataException($"{side} residency exited {result.Exit} with {lines.Length} rows.\n{result.Error}");
            var banner = Regex.Match(lines[0], @"^(Direct3D11 feature level .+), process [1-9][0-9]*$");
            if (!banner.Success) throw new InvalidDataException($"Unexpected {side} graphics device: {lines[0]}");
            var rows = new AtlasSample[stages.Length];
            for (int i = 0; i < rows.Length; ++i)
            {
                var sample = rows[i] = JsonSerializer.Deserialize<AtlasSample>(lines[i + 1], json)
                    ?? throw new InvalidDataException($"Missing {side} sample {i}.");
                long? delta = i == 0 ? null : sample.ResidentAtlasBytes - rows[i - 1].ResidentAtlasBytes;
                if (sample.Stage != stages[i] || sample.Utc.Offset != TimeSpan.Zero ||
                    !double.IsFinite(sample.ElapsedSeconds) || sample.ElapsedSeconds < 0 ||
                    i > 0 && sample.ElapsedSeconds < rows[i - 1].ElapsedSeconds ||
                    sample.ResidentAtlasBytes < 0 || sample.ResidentAtlasBytesDelta != delta ||
                    sample.SpriteLeases < 0 || sample.WindImageEntries < 0 ||
                    sample.WindImageLeases < sample.WindImageEntries || sample.WindAtlasLeases < sample.AtlasPages.Length ||
                    sample.PreloadLeases < 0 || sample.RetiredAtlasPagesSincePreviousSample < 0 ||
                    sample.RetiredSpriteLeasesSincePreviousSample < 0 ||
                    sample.CpuOwnedSpriteBytes < 0 || sample.CpuCachedAtlasBytes < 0 ||
                    !Sorted(sample.AtlasPages) || !Sorted(sample.ResidentAtlasPages))
                    throw new InvalidDataException($"Inconsistent {side} snapshot {stages[i]}.");
            }
            if (rows[^1].RetiredSpriteLeasesSincePreviousSample == 0 || rows[^1].RetiredAtlasPagesSincePreviousSample == 0 ||
                rows[^2].RetiredAtlasPagesSincePreviousSample != 0 || rows[^2].ResidentAtlasBytes == 0)
                throw new InvalidDataException($"Missing {side} release or pause/resume evidence.");
            return (banner.Groups[1].Value, rows);
        }

        static bool Sorted(string[] pages) =>
            pages.All(p => !string.IsNullOrEmpty(p)) && pages.SequenceEqual(pages.Distinct().Order(StringComparer.Ordinal));

        var reference = ReadSamples(true);
        var actual = ReadSamples(false);
        if (reference.Driver != actual.Driver) throw new InvalidDataException("Different D3D11 feature levels.");
        var comparisons = new AtlasComparison[stages.Length];
        for (int i = 0; i < stages.Length; ++i)
        {
            var a = reference.Samples[i];
            var b = actual.Samples[i];
            // Compare the game's page accounting. DXGI tracks other allocations
            // in the process too. Timed snapshots can sample different sprites.
            if (!a.AtlasPages.SequenceEqual(b.AtlasPages) || !a.ResidentAtlasPages.SequenceEqual(b.ResidentAtlasPages) ||
                a.ResidentAtlasBytes != b.ResidentAtlasBytes || a.PreloadLeases != b.PreloadLeases ||
                a.CpuOwnedSpriteBytes != b.CpuOwnedSpriteBytes || a.CpuCachedAtlasBytes != b.CpuCachedAtlasBytes ||
                a.MemoryPressure != b.MemoryPressure || a.DxgiLocalBytes.HasValue != b.DxgiLocalBytes.HasValue ||
                a.DxgiNonLocalBytes.HasValue != b.DxgiNonLocalBytes.HasValue)
                throw new InvalidDataException($"Atlas residency differs at {a.Stage}. See both residency logs.");
            bool same = a.SpriteLeases == b.SpriteLeases && a.WindImageEntries == b.WindImageEntries &&
                a.WindImageLeases == b.WindImageLeases && a.WindAtlasLeases == b.WindAtlasLeases;
            comparisons[i] = new(a.Stage, a, b, same);
            Console.WriteLine($"PASS {a.Stage} {a.ResidentAtlasBytes} resident bytes, sprites {a.SpriteLeases}/{b.SpriteLeases}");
        }
        return comparisons;
    }
}
