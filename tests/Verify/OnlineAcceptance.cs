using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

internal static partial class FlipsideAcceptance
{
    // Keep the original peer UI and all race assertions. The ASP.NET server is
    // hosted separately, so that only the real client path is compiled to C++.
    internal static void PrepareOnline(string root, string path, bool latency)
    {
        static string Prepare(string path, string declaration, string first, string after, string marker, string entry)
        {
            var source = File.ReadAllText(path).ReplaceLineEndings("\n");
            int signature = source.IndexOf(declaration, StringComparison.Ordinal);
            int start = source.IndexOf(first, StringComparison.Ordinal);
            int cleanup = source.IndexOf("        }\n        finally\n        {\n            await relay.StopAsync();", StringComparison.Ordinal);
            int types = source.IndexOf(after, StringComparison.Ordinal);
            if (signature < 0 || start < signature || cleanup < start || types < cleanup ||
                !source.Contains("RelayApplication.Build(", StringComparison.Ordinal) ||
                !source.Contains(marker, StringComparison.Ordinal))
                throw new InvalidDataException($"{Path.GetFileName(path)} no longer matches the expected test structure.");
            return source[..signature].Replace("using Flipside.Server;\n", "", StringComparison.Ordinal)
                + "    public static void " + entry + "\n    {\n" + source[start..cleanup] + "    }\n\n" + source[types..];
        }
        var client = Prepare(path, "    public static async Task Run()", "            using (var console = new Peer(",
            "    private sealed class Peer : IDisposable", "state hashes", "Run(Uri address)");
        var results = Prepare(Path.Combine(Path.GetDirectoryName(path)!, "OnlineResultChecks.cs"),
            "    internal static async Task CheckResults()", "            byte[] inputs = File.ReadAllBytes(",
            "    private static RoomScore PlayRound(", "two complete one-lap races", "CheckResults(Uri endpoint)");
        var dir = Directory.CreateDirectory(Path.Combine(root, "artifacts", latency ? "latency-source" : "online-source"));
        if (latency)
        {
            var full = File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "OnlineLatencyChecks.cs")).ReplaceLineEndings("\n");
            int main = full.IndexOf("    internal static async Task MeasureLatency()", StringComparison.Ordinal);
            int scenario = full.IndexOf("    private static void RunLinkScenario(", StringComparison.Ordinal);
            const string report = "        first.Report(deliveries);";
            if (main < 0 || scenario < main || full.Split(report).Length != 2 ||
                !full.Contains("DelayedRelay.Start(", StringComparison.Ordinal) ||
                !full.Contains("FinalMeasuredFrame = 365;", StringComparison.Ordinal) ||
                !full.Contains("probes.Count < 7", StringComparison.Ordinal))
                throw new InvalidDataException("Unexpected Flipside latency test structure.");
            // Preserve the host/guest loop, timeouts, sampling and assertions.
            // Stop the clock before importing the proxy's packet timestamps.
            string code = full[..main].Replace("using Flipside.Server;\n", "", StringComparison.Ordinal) +
                full[scenario..].Replace(report, "        ReadDeliveries(deliveries, nominalRtt);\n" + report, StringComparison.Ordinal);
            File.WriteAllText(Path.Combine(dir.FullName, "OnlineLatency.cs"), code);
        }
        File.WriteAllText(Path.Combine(dir.FullName, "OnlineClient.cs"), client);
        File.WriteAllText(Path.Combine(dir.FullName, "OnlineResults.cs"), results);
        Console.WriteLine("Prepared the loopback client checks in " + dir.FullName);
    }

    private static T WithLoopbackRelay<T>(string work, string side, string server, Func<string, string, T> test,
        params string[] serviceArgs)
    {
        string temp = Directory.CreateDirectory(Path.Combine(work, "userdata", $"{side} {Guid.NewGuid():N}")).FullName;
        using var service = new Process();
        var info = service.StartInfo;
        info.FileName = "dotnet";
        info.UseShellExecute = false;
        info.CreateNoWindow = true;
        info.WindowStyle = ProcessWindowStyle.Hidden;
        info.RedirectStandardError = info.RedirectStandardOutput = true;
        info.WorkingDirectory = Path.GetDirectoryName(server)!;
        info.Environment["TMP"] = info.Environment["TEMP"] = temp;
        string[] options = serviceArgs.Length > 0 ? [server, .. serviceArgs] :
            [server, "--urls", "http://127.0.0.1:0", "--Logging:LogLevel:Microsoft.Hosting.Lifetime", "Information"];
        foreach (string option in options) info.ArgumentList.Add(option);
        if (!service.Start()) throw new InvalidOperationException("Unable to launch " + server);
        var messages = service.StandardError.ReadToEndAsync();
        var startup = new StringBuilder();
        Task<string>? tail = null;
        try
        {
            string? port = null;
            using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(45));
            while (service.StandardOutput.ReadLineAsync(wait.Token).AsTask().GetAwaiter().GetResult() is { } line)
            {
                startup.AppendLine(line);
                var endpoint = Regex.Match(line, @"http://127\.0\.0\.1:(\d+)");
                if (endpoint.Success)
                {
                    port = endpoint.Groups[1].Value;
                    break;
                }
            }
            if (port == null) throw new InvalidOperationException("Relay did not open an IPv4 loopback listener.");
            tail = service.StandardOutput.ReadToEndAsync();
            return test(port, temp);
        }
        finally
        {
            if (!service.HasExited) service.Kill(true);
            service.WaitForExit();
            File.WriteAllText(Path.Combine(work, "logs", side + "-relay.txt"), startup.ToString() + tail?.Result + messages.Result);
        }
    }

    private sealed record SessionResult(string Client, int MatchingStates, long Milliseconds, string Results, long ResultsMilliseconds);
    private static SessionResult[] TestOnlineSuite(string work, string host, string dll, string exe, string server)
    {
        string fixture = Path.Combine(Path.GetDirectoryName(dll)!, "Fixtures", "track1-dual.inputs");
        string folder = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(exe)!, "Fixtures")).FullName;
        File.Copy(fixture, Path.Combine(folder, Path.GetFileName(fixture)), true);

        (string Output, long Milliseconds) Execute(bool managed, bool results)
        {
            string side = (managed ? "managed" : "native") + (results ? "-results" : "");
            return WithLoopbackRelay(work, side, server, (port, temp) =>
            {
                var timer = Stopwatch.StartNew();
                string[] args = results ? [port, "results"] : [port];
                var result = ProcessRunner.Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                    managed ? [dll, .. args] : args, new() { ["TEMP"] = temp, ["TMP"] = temp },
                    expected: null, timeout: 300_000);
                timer.Stop();
                File.WriteAllText(Path.Combine(work, "logs", side + "-client.txt"), result.Output + result.Error);
                if (result.Exit != 0 || result.Error.Length != 0)
                    throw new Exception($"Local relay validation failed for {side} ({result.Exit}).\n{result.Output}\n{result.Error}");
                return (result.Output, timer.ElapsedMilliseconds);
            });
        }

        SessionResult Test(bool managed)
        {
            string side = managed ? "managed" : "native";
            var race = Execute(managed, false);
            var count = Regex.Match(race.Output, @"PASS (\d+) matching two-client state hashes\.");
            if (!count.Success || int.Parse(count.Groups[1].Value) < 40 ||
                !race.Output.Contains("PASS controller room presets", StringComparison.Ordinal) ||
                !race.Output.Contains("frame 220 and returned to the lobby after disconnect.", StringComparison.Ordinal))
                throw new Exception($"Local relay validation failed for {side}.\n{race.Output}");
            int matches = int.Parse(count.Groups[1].Value);
            Console.WriteLine($"PASS {side} controllers, join, {matches} matching peer states, disconnect");
            var results = Execute(managed, true);
            if (!results.Output.Contains("PASS verified two complete one-lap races", StringComparison.Ordinal) ||
                !results.Output.Contains("actual rematch and exit buttons", StringComparison.Ordinal) ||
                !results.Output.Contains("rejoining the recreated room.", StringComparison.Ordinal))
                throw new Exception($"Incomplete local result test for {side}.\n{results.Output}");
            Console.WriteLine($"PASS {side} results, rematch, room score, exit and rejoin");
            return new(side, matches, race.Milliseconds, results.Output.Trim(), results.Milliseconds);
        }
        return [Test(true), Test(false)];
    }
}
