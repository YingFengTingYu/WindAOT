using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record CourseFixture(uint Seed, int Laps, int Frames, int Winner, int Score,
        string FinalState, string TrajectorySha256);
    private sealed record CourseRun(int Track, string InputSha256, string FixtureSha256,
        CourseFixture Result, long ManagedMilliseconds, long NativeMilliseconds);

    private static CourseRun[] TestCourses(string work, string host, string dll, string exe)
    {
        string fixtures = Path.Combine(Path.GetDirectoryName(dll)!, "Fixtures");
        var runs = new List<CourseRun>();
        // Start with a shorter recording so a bad build fails quickly.
        var entries = Enumerable.Range(2, 14).Select(track =>
        {
            string stem = Path.Combine(fixtures, $"track{track:D2}-dual");
            string file = stem + ".json";
            var expected = JsonSerializer.Deserialize<CourseFixture>(File.ReadAllBytes(file))
                ?? throw new InvalidDataException(file);
            string input = stem + ".inputs";
            if (expected.Seed != 37 || expected.Laps != 3 || expected.Frames <= 0 ||
                new FileInfo(input).Length != expected.Frames * 2L || expected.TrajectorySha256.Length != 64 ||
                expected.FinalState.Length != 8)
                throw new InvalidDataException($"Invalid course fixture: {file}");
            return (track, input, file, expected);
        }).OrderBy(e => e.expected.Frames);
        foreach (var (track, input, file, expected) in entries)
        {
            string[] actualArgs = [track.ToString(CultureInfo.InvariantCulture), input];
            string inputHash = FileHash(input);
            string jsonHash = FileHash(file);
            string[] target =
            [
                expected.Frames.ToString(CultureInfo.InvariantCulture),
                expected.Winner.ToString(CultureInfo.InvariantCulture),
                expected.Score.ToString(CultureInfo.InvariantCulture),
                expected.FinalState,
                expected.TrajectorySha256
            ];
            long Check(bool managed)
            {
                string who = managed ? "managed" : "native";
                string tag = $"{who}-course-{track:D2}";
                string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{tag} {Guid.NewGuid():N}")).FullName;
                var clock = Stopwatch.StartNew();
                var result = Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                    managed ? [dll, .. actualArgs] : actualArgs, new() { ["TEMP"] = temp, ["TMP"] = temp },
                    expected: null, timeout: 1_800_000);
                clock.Stop();
                File.WriteAllText(Path.Combine(work, "logs", tag + ".txt"), result.Output + result.Error);
                if (result.Exit != 0 || result.Error.Length != 0 ||
                    result.Output != string.Join('\n', target) + "\n")
                    throw new InvalidDataException($"{tag} exit {result.Exit}, expected {string.Join(' ', target)}, got {result.Output}{result.Error}");
                return clock.ElapsedMilliseconds;
            }
            long reference = Check(true), native = Check(false);
            if (FileHash(input) != inputHash || FileHash(file) != jsonHash)
                throw new IOException($"Course {track} recording changed during verification.");
            runs.Add(new(track, inputHash, jsonHash, expected, reference, native));
            Console.WriteLine($"PASS course {track:D2} ticks={expected.Frames} state={expected.FinalState} trajectory={expected.TrajectorySha256} .NET={reference}ms C++={native}ms");
        }
        return runs.OrderBy(entry => entry.Track).ToArray();
    }
}
