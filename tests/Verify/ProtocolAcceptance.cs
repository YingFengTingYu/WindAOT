using System.Diagnostics;
using System.Text.RegularExpressions;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    internal static void PrepareProtocol(string root, string path)
    {
        // The original test accepts an external URI but also references ASP.NET
        // to create an in-process service. Keep the client body and its deadline
        // intact. Run the real service in its own process for each comparison.
        string source = File.ReadAllText(path).ReplaceLineEndings("\n");
        int imports = source.IndexOf("using Flipside.Server;", StringComparison.Ordinal);
        int start = source.IndexOf("using var deadline =", StringComparison.Ordinal);
        int open = source.IndexOf("try\n{\n    await CheckVersionAsync();", StringComparison.Ordinal);
        int close = source.IndexOf("}\nfinally\n{\n    if (service is not null)", StringComparison.Ordinal);
        int functions = source.IndexOf("async Task CheckVersionAsync()", StringComparison.Ordinal);
        if (imports < 0 || start <= imports || open <= start || close <= open || functions <= close ||
            !source.Contains("await CheckStallAsync();", StringComparison.Ordinal) ||
            !source.Contains("RelayApplication.Build(", StringComparison.Ordinal))
            throw new InvalidDataException("Flipside.Network.Checks no longer matches the expected client structure.");
        string program = source[..imports] + "Uri endpoint = new Uri(args[0]);\n" +
            source[start..open] + source[(open + "try\n{\n".Length)..close] + "\n" + source[functions..];
        string folder = Directory.CreateDirectory(Path.Combine(root, "artifacts", "protocol-source")).FullName;
        File.WriteAllText(Path.Combine(folder, "ProtocolClient.cs"), program);
        Console.WriteLine("Prepared the protocol client in " + folder);
    }

    private sealed record ProtocolRun(string Client, int Lines, int OrderedFrames, long Milliseconds);

    private static ProtocolRun[] TestProtocol(string work, string host, string dll, string exe, string server)
    {
        string? reference = null;
        ProtocolRun Execute(bool managed)
        {
            string side = managed ? "managed" : "native";
            return WithLoopbackRelay(work, side, server, (port, temp) =>
            {
                string address = $"ws://127.0.0.1:{port}/race";
                var timer = Stopwatch.StartNew();
                var result = Run(Path.GetDirectoryName(managed ? dll : exe)!, managed ? host : exe,
                    managed ? [dll, address] : [address], new() { ["TEMP"] = temp, ["TMP"] = temp },
                    expected: null, timeout: 90_000);
                timer.Stop();
                File.WriteAllText(Path.Combine(work, "logs", side + "-client.txt"), result.Output + result.Error);
                var lines = result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                if (result.Exit != 0 || result.Error.Length != 0 || lines.Length != 12 ||
                    lines[^1] != "All network checks passed." ||
                    !result.Output.Contains("fragmented handshake.", StringComparison.Ordinal) ||
                    !result.Output.Contains("21 seconds of uneven loading", StringComparison.Ordinal) ||
                    !result.Output.Contains("Timed out a missing input", StringComparison.Ordinal))
                    throw new InvalidDataException($"Protocol check failed for {side} ({result.Exit}).\n{result.Output}\n{result.Error}");

                // The wall clock differs. The client has already enforced the
                // 25 Hz rate limit, checked every ordered frame and checked the score.
                const string duration = @"(Confirmed 50 ordered two-seat frames in )\d+[.,]\d{2}s";
                if (Regex.Matches(result.Output, duration).Count != 1)
                    throw new InvalidDataException($"Missing timed protocol test for {side}.");
                var normal = Regex.Replace(result.Output, duration, "$1<elapsed>");
                reference ??= normal;
                if (normal != reference) throw new InvalidDataException("Protocol output differs from .NET. See the client logs.");
                Console.WriteLine($"PASS {side} protocol, {lines.Length} log lines, 50 ordered frames, {timer.ElapsedMilliseconds}ms");
                return new ProtocolRun(side, lines.Length, 50, timer.ElapsedMilliseconds);
            });
        }
        return [Execute(true), Execute(false)];
    }
}
