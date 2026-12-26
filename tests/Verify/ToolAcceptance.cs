using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record ToolResult(string Check, long ManagedMilliseconds, long NativeMilliseconds,
        string[] ManagedOutput, string[] NativeOutput, Dictionary<string, string> IdenticalFiles, string? Failure);

    // Compare the game state, not timing or the runtime-specific object headers.
    private static string[] PerformanceStates(string[] lines)
    {
        const string row = @"^\s*3\s+(solo|split)\s+(\d+\.\d{3}) / (\s*\d+\.\d{3})\s+\d+\s+" +
            @"(\d+\.\d{3}) / (\s*\d+\.\d{3})\s+\d+\s+([0-9A-F]{8})$";
        if (lines.Length != 3 || !lines[0].Contains("B/tick", StringComparison.Ordinal) ||
            !lines[0].Contains("B/draw", StringComparison.Ordinal))
            throw new InvalidDataException("Missing performance summary.");
        var states = new string[2];
        for (int i = 0; i < states.Length; i++)
        {
            var match = Regex.Match(lines[i + 1], row, RegexOptions.CultureInvariant);
            if (!match.Success || match.Groups[1].Value != (i == 0 ? "solo" : "split"))
                throw new InvalidDataException("Unexpected performance row: " + lines[i + 1]);
            states[i] = match.Groups[6].Value;
        }
        return states;
    }

    private static ToolResult[] TestTools(string work, string host, string dll, string exe, string assets)
    {
        string fixtures = Path.Combine(Path.GetDirectoryName(dll)!, "Fixtures");
        string installed = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(exe)!, "Fixtures")).FullName;
        foreach (string file in Directory.EnumerateFiles(fixtures, "track*-dual.*"))
            File.Copy(file, Path.Combine(installed, Path.GetFileName(file)), true);
        var results = new List<ToolResult>();
        foreach (string check in new[] { "perf", "atlas", "solo", "dual", "course-replays", "record" })
        {
            var paths = new string[2];
            var times = new long[2];
            string[][] lines = [[], []];
            var files = new Dictionary<string, string>();
            string? failure = null;
            try
            {
                for (int i = 0; i < 2; i++)
                {
                    string side = i == 0 ? "managed" : "native";
                    string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{side} {check} {Guid.NewGuid():N}")).FullName;
                    paths[i] = Path.Combine(temp, "output");
                    string[] args = check switch
                    {
                        "perf" => ["perf", "3"],
                        "atlas" => ["atlas", assets],
                        "solo" => ["flash-samples", paths[i], fixtures, "260", "20", "solo", "3"],
                        "dual" => ["flash-samples", paths[i], fixtures, "260", "20", "dual", "--diagnose", "121", "125"],
                        "record" => ["course-replays", "--record", paths[i], "--prefix", fixtures, "3"],
                        _ => ["course-replays", "3", "7"]
                    };
                    var clock = Stopwatch.StartNew();
                    var run = Run(Path.GetDirectoryName(i == 0 ? dll : exe)!, i == 0 ? host : exe,
                        i == 0 ? [dll, .. args] : args, new() { ["TEMP"] = temp, ["TMP"] = temp },
                        expected: null, timeout: 600_000);
                    times[i] = clock.ElapsedMilliseconds;
                    File.WriteAllText(Path.Combine(work, "logs", $"{side}-{check}.txt"), run.Output + run.Error);
                    if (run.Exit != 0 || run.Error.Length != 0)
                        throw new InvalidDataException($"{side} {check} exit {run.Exit}: {run.Error}");
                    lines[i] = run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                }

                if (check == "perf")
                {
                    if (!PerformanceStates(lines[0]).SequenceEqual(PerformanceStates(lines[1])))
                        throw new InvalidDataException("Different state after the draw/tick workload.");
                }
                else if (check == "course-replays")
                {
                    // Parallel completion order is not part of the result.
                    var expected = new List<string>();
                    foreach (int track in new[] { 3, 7 })
                    {
                        string name = "track" + track.ToString("D2", CultureInfo.InvariantCulture) + "-dual.json";
                        var meta = JsonSerializer.Deserialize<CourseFixture>(File.ReadAllBytes(Path.Combine(fixtures, name)))
                            ?? throw new InvalidDataException(name);
                        expected.Add($"PASS track {track}, {meta.Frames} ticks, winning seat {meta.Winner + 1}, state {meta.FinalState}.");
                    }
                    if (lines.Any(output => !output.Order(StringComparer.Ordinal).SequenceEqual(expected)))
                        throw new InvalidDataException("Missing or incorrect parallel replay results.");
                }
                else if (lines[0].Length == 0 || !lines[0].SequenceEqual(lines[1]))
                    throw new InvalidDataException("Console output differs.");

                if (check == "atlas" && (!lines[0].Any(s => s.StartsWith("PASS atlas:", StringComparison.Ordinal)) ||
                    !lines[0].Any(s => s.StartsWith("Verified ", StringComparison.Ordinal))))
                    throw new InvalidDataException("Incomplete atlas verification.");
                if (check is "solo" or "dual" or "record")
                {
                    string[] names = check switch
                    {
                        "record" => ["track03-dual.inputs", "track03-dual.json"],
                        "dual" => Enumerable.Range(1, 15).Select(t => $"track{t:D2}.json").ToArray(),
                        _ => ["track03.json"]
                    };
                    foreach (string name in names)
                    {
                        string expected = FileHash(Path.Combine(paths[0], name));
                        if (expected != FileHash(Path.Combine(paths[1], name)))
                            throw new InvalidDataException("Different file content: " + name);
                        files.Add(name, expected);
                    }
                    if (check == "record")
                    {
                        if (files[names[0]] != FileHash(Path.Combine(fixtures, names[0])) ||
                            JsonSerializer.Deserialize<CourseFixture>(File.ReadAllBytes(Path.Combine(paths[0], names[1]))) !=
                            JsonSerializer.Deserialize<CourseFixture>(File.ReadAllBytes(Path.Combine(fixtures, names[1]))))
                            throw new InvalidDataException("The recording differs from the original fixture.");
                    }
                    else
                    {
                        bool obstacles = false;
                        foreach (string name in names)
                        {
                            using var trace = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(paths[0], name)));
                            var root = trace.RootElement;
                            if (root.GetProperty("dual").GetBoolean() != (check == "dual") ||
                                root.GetProperty("track").GetInt32() != int.Parse(name.AsSpan(5, 2), CultureInfo.InvariantCulture) ||
                                root.GetProperty("rows").GetArrayLength() != 14 ||
                                root.GetProperty("checkpoints").GetArrayLength() != (check == "dual" ? 50 : 0))
                                throw new InvalidDataException($"Incomplete state or substep observations in {name}.");
                            obstacles |= root.GetProperty("bodies").GetArrayLength() != 0;
                        }
                        if (check == "dual" && !obstacles)
                            throw new InvalidDataException("No moving obstacles were sampled.");
                    }
                }
            }
            catch (Exception e) { failure = e.Message; }
            Console.WriteLine(failure == null ? $"PASS {check}" : $"FAIL {check} {failure}");
            results.Add(new(check, times[0], times[1], lines[0], lines[1], files, failure));
        }
        return results.ToArray();
    }
}
