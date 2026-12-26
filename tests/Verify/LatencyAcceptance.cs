using System.Globalization;
using System.Text.RegularExpressions;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record LinkRun(string Client, int AddedRttMs, int[] Samples, string[] Lines, string PacketLogSha256);

    private static LinkRun[] TestLatency(string work, string host, string dll, string exe, string relay, string proxy)
    {
        var runs = new List<LinkRun>();
        foreach (int rtt in new[] { 0, 50, 100, 200 })
        foreach (bool managed in new[] { true, false })
        {
            string client = managed ? "managed" : "native";
            string delay = rtt.ToString(CultureInfo.InvariantCulture);
            string tag = $"latency-{client}-{delay}";
            runs.Add(WithLoopbackRelay(work, tag, relay, (port, _) =>
                WithLoopbackRelay(work, tag + "-proxy", proxy, (proxyPort, temp) =>
                {
                    string[] options = [proxyPort, "latency", delay];
                    var result = Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                        managed ? [dll, .. options] : options, new() { ["TEMP"] = temp, ["TMP"] = temp },
                        expected: null, timeout: 110_000);
                    File.WriteAllText(Path.Combine(work, "logs", tag + ".txt"), result.Output + result.Error);
                    var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (result.Exit != 0 || result.Error != "" || lines.Length != 5 ||
                        !lines[0].StartsWith($"RTT +{delay} ms,", StringComparison.Ordinal))
                        throw new InvalidDataException($"{tag} exit {result.Exit}.\n{result.Output}{result.Error}");
                    var counts = new int[2];
                    for (int i = 0; i < counts.Length; i++)
                    {
                        var match = Regex.Match(lines[2 * i + 1], $@"^  seat {i + 1}, n=(\d+), confirm p50/p95/max ");
                        if (!match.Success || !int.TryParse(match.Groups[1].Value, out counts[i]) || counts[i] < 7 ||
                            !lines[2 * i + 2].Contains("ticks/s, draw gap p50/p95/max ", StringComparison.Ordinal))
                            throw new InvalidDataException($"Incomplete report from {tag}, seat {i + 1}.");
                    }
                    Console.WriteLine($"PASS {tag}, probes={counts[0]}/{counts[1]}");
                    return new LinkRun(client, rtt, counts, lines, FileHash(Path.Combine(temp, "packets.bin")));
                }, port, delay)));
        }
        return runs.ToArray();
    }
}
