using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    internal static void PrepareLayoutActions(string root, string path)
    {
        // Keep the original layout test intact. Exercise the input/resize
        // assertions following its fixed-color check in a second class.
        var source = File.ReadAllText(path).ReplaceLineEndings("\n");
        const string definition = "internal static class LayoutChecks";
        const string original = """Require(fill == 0xFF215B64, "The layout mode switch did not draw its button background.");""";
        const string check = """Require(bounds.Width > 5 && bounds.Height > 5 && (fill >> 24) == 255, "Invalid layout switch bounds or opacity.");""";
        if (source.Split(original).Length != 2 || source.Split(definition).Length != 2 ||
            !source.Contains("CheckLayoutEditor(run, window);", StringComparison.Ordinal) ||
            !source.Contains("touch-preview", StringComparison.Ordinal))
            throw new InvalidDataException("LayoutChecks no longer contains the known single-pixel test.");
        var copy = source.Replace(definition, "internal static class LayoutActions", StringComparison.Ordinal)
            .Replace(original, check, StringComparison.Ordinal);
        string folder = Directory.CreateDirectory(Path.Combine(root, "artifacts", "layout-source")).FullName;
        File.WriteAllText(Path.Combine(folder, "LayoutActions.cs"), copy);
        Console.WriteLine("Prepared a separate layout interaction test in " + folder);
    }

    private sealed record Snapshot(string File, string ManagedSha256, string NativeSha256, bool Synchronized)
    {
        public bool Identical => ManagedSha256 == NativeSha256;
    }

    internal sealed record AtlasLoad(int Managed, int Native, int Total)
    {
        public bool Identical => Managed == Native;
    }

    // OpeningChecks budgets preloading by wall time (3 ms). Its final sample
    // counts the resident pages on the first draw, not a fixed asset set.
    // Keep both observations. Require the exact success message, a matching
    // total, and the original assertion that a nonempty proper subset is loaded.
    internal static AtlasLoad CompareOpening(string[] reference, string[] actual)
    {
        static (int Loaded, int Total) Parse(string[] lines)
        {
            const string pattern = @"\APASS budget, cancellation, resize, required loads under pressure and handoff \(([0-9]+)/([0-9]+) atlas pages loaded\)\.\z";
            var match = System.Text.RegularExpressions.Regex.Match(lines.Length == 1 ? lines[0] : "", pattern);
            if (!match.Success || !int.TryParse(match.Groups[1].Value, out int loaded) ||
                !int.TryParse(match.Groups[2].Value, out int total) || loaded <= 0 || loaded >= total)
                throw new InvalidDataException("Unexpected race opening output: " + string.Join(" | ", lines));
            return (loaded, total);
        }

        var managed = Parse(reference);
        var native = Parse(actual);
        if (managed.Total != native.Total)
            throw new InvalidDataException($"Atlas page totals differ: {managed.Total} and {native.Total}.");
        return new(managed.Loaded, native.Loaded, managed.Total);
    }

    private sealed record OfflineResult(string Check, long ManagedMilliseconds, long NativeMilliseconds,
        string[] Lines, Snapshot[] Snapshots, string? Failure = null, AtlasLoad? Opening = null);

    private static OfflineResult TestOffline(string work, string host, string dll, string exe, string check)
    {
        string folder = Path.GetDirectoryName(exe)!;
        string session = Path.Combine(work, "userdata", $"验证 {check} {Guid.NewGuid():N}");
        bool images = check is "player" or "menus" or "editor";
        var failures = new List<string>();
        (string[] Lines, long Milliseconds, Dictionary<string, string> Images) Execute(bool managed)
        {
            string subject = managed ? "managed" : "native";
            string temp = Directory.CreateDirectory(Path.Combine(session, subject)).FullName;
            string[] options = images ? [check, temp] : [check];
            var watch = Stopwatch.StartNew();
            var result = Run(managed ? Path.GetDirectoryName(dll)! : folder, managed ? host : exe,
                managed ? [dll, .. options] : options, new() { ["TEMP"] = temp, ["TMP"] = temp }, expected: null, timeout: 600_000);
            watch.Stop();
            File.WriteAllText(Path.Combine(work, "logs", $"{subject}-{check}.txt"), result.Output + result.Error);
            if (result.Exit != 0 || result.Error != "")
            {
                // Record both sides even when the supplied reference fails.
                // A matching error still fails the suite.
                failures.Add($"{subject} {check} failed with {result.Exit}.\n{result.Output}\n{result.Error}");
                return ([], watch.ElapsedMilliseconds, new());
            }
            string[] lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
            if (check == "player" && lines.Length > 0 && lines[^1] == temp) lines = lines[..^1];
            if (lines.Length == 0) throw new Exception($"{check} produced no output.");
            if (check == "layout-actions" && (lines.Count(s => s.StartsWith("PASS ", StringComparison.Ordinal)) != 6 ||
                !lines.Any(s => s.Contains("including rotation and inset changes", StringComparison.Ordinal))))
                throw new InvalidDataException($"Incomplete layout interaction check for {subject}.");
            var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
            if (images)
            {
                var pattern = check == "player" ? "*.png" : "*.rgba";
                foreach (var file in Directory.EnumerateFiles(temp, pattern, SearchOption.AllDirectories))
                {
                    string relative = Path.GetRelativePath(temp, file).Replace('\\', '/');
                    if (check != "player")
                    {
                        string[] size = relative.Split('/')[0].Split('x');
                        if (size.Length != 2 || !int.TryParse(size[0], out int w) || !int.TryParse(size[1], out int h) ||
                            w <= 0 || h <= 0 || new FileInfo(file).Length != checked((long)w * h * 4))
                            throw new Exception($"Wrong RGBA length for {relative}.");
                    }
                    hashes.Add(relative, FileHash(file));
                }
                if (hashes.Count != (check == "player" ? 19 : 12)) throw new Exception($"Missing {check} snapshots.");
            }
            return (lines, watch.ElapsedMilliseconds, hashes);
        }

        var reference = Execute(true);
        var actual = Execute(false);
        if (failures.Count > 0)
        {
            Console.WriteLine($"FAIL {check} ({failures.Count} process errors). See logs under {work}.");
            return new(check, reference.Milliseconds, actual.Milliseconds, actual.Lines, [], string.Join(Environment.NewLine, failures));
        }
        if (check == "opening")
        {
            var sample = CompareOpening(reference.Lines, actual.Lines);
            Console.WriteLine($"PASS opening .NET {sample.Managed}/{sample.Total}, C++ {sample.Native}/{sample.Total} atlas pages, exact count match={sample.Identical}");
            return new(check, reference.Milliseconds, actual.Milliseconds, actual.Lines, [], Opening: sample);
        }
        if (!reference.Lines.SequenceEqual(actual.Lines))
            throw new Exception($"{check} output mismatch. Compare managed-{check}.txt and native-{check}.txt under {work}.");
        // PlayerChecks samples an asynchronous demo. Its background is not locked
        // to the UI tick. MenuFrames explicitly waits for the producer and requires
        // exact RGBA matches. Non-menu captures always require identical PNGs.
        var snapshots = reference.Images.OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => new Snapshot(p.Key, p.Value, actual.Images[p.Key],
                check is "menus" or "editor" || Path.GetFileNameWithoutExtension(p.Key) is "intro" or "countdown" or "driving" or "pause"))
            .ToArray();
        var stable = snapshots.Where(s => s.Synchronized).ToArray();
        var errors = stable.Where(s => !s.Identical).Select(s => s.File).ToArray();
        if (errors.Length > 0) throw new Exception($"{check} frame mismatch under {session}: {string.Join(", ", errors)}");
        var detail = images ? $", all {stable.Length} synchronized frames identical, {snapshots.Count(s => s.Identical)}/{snapshots.Length} overall" : "";
        Console.WriteLine($"PASS {check} .NET and C++ output match{detail}");
        return new(check, reference.Milliseconds, actual.Milliseconds, actual.Lines, snapshots);
    }

    private static OfflineResult[] TestOfflineSuite(string work, string host, string dll, string exe)
    {
        string fixtures = Path.Combine(Path.GetDirectoryName(dll)!, "Fixtures");
        string destination = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(exe)!, "Fixtures")).FullName;
        foreach (var file in Directory.EnumerateFiles(fixtures))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), true);
        string[] checks = ["replay", "finish", "tracks", "physics", "scores", "languages", "layout", "player", "menus"];
        using var image = new PEReader(File.OpenRead(dll));
        var metadata = image.GetMetadataReader();
        if (metadata.TypeDefinitions.Any(h => metadata.StringComparer.Equals(metadata.GetTypeDefinition(h).Name, "OpeningChecks")))
            checks = [.. checks, "registry", "opening", "audio-priority", "gamepad", "frame-rate", "pressure", "editor"];
        if (metadata.TypeDefinitions.Any(h => metadata.StringComparer.Equals(metadata.GetTypeDefinition(h).Name, "LayoutActions")))
            checks = [.. checks, "layout-actions"];
        var results = new List<OfflineResult>();
        foreach (string check in checks)
        {
            try { results.Add(TestOffline(work, host, dll, exe, check)); }
            catch (Exception e)
            {
                results.Add(new(check, 0, 0, [], [], e.Message));
                Console.WriteLine($"FAIL {check} {e.Message}");
            }
        }
        return results.ToArray();
    }
}
