using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using static ProcessRunner;

internal static partial class FlipsideAcceptance
{
    private sealed record PeerRun(string Host, string Guest, string GuestImageSha256, string RecordingSha256,
        int Frames, int Checkpoints, string FinalState, long Milliseconds);

    private static PeerRun[] TestPeers(string work, string target, string dll, string exe,
        string relay, string fixture, string? nativeGuest)
    {
        const string receive = "Flipside.Network.LockstepClient::Handle";
        const int frames = 2660;
        if (new FileInfo(fixture).Length != 2 * frames)
            throw new InvalidDataException("Use the 2660-tick track1-dual.inputs recording.");
        string hash = FileHash(fixture);
        string other = target == "x64" ? "x86" : "x64";
        string hostDir = Path.GetDirectoryName(exe)!;
        string manifest = Path.Combine(work, "generated", "windaot.json");

        PeerRun RunPair(string guest, bool managed)
        {
            string label = (managed ? "managed-" : "native-") + other;
            string guestHash = FileHash(managed ? dll : guest);
            return WithLoopbackRelay(work, label, relay, (port, temp) =>
            {
                var timer = Stopwatch.StartNew();
                string address = $"ws://127.0.0.1:{port}/race";
                string room = "Wind" + Guid.NewGuid().ToString("N")[..12];
                string log = Path.Combine(work, "logs", label);
                var observer = new LiveProfile(manifest, receive);
                if (!observer.Supported) throw new InvalidOperationException("Peer verification requires live diagnostics.");
                using var player = new Process();
                var info = player.StartInfo;
                info.FileName = exe;
                info.WorkingDirectory = hostDir;
                info.UseShellExecute = false;
                info.WindowStyle = ProcessWindowStyle.Hidden;
                info.CreateNoWindow = true;
                info.RedirectStandardError = info.RedirectStandardOutput = true;
                info.Environment["TEMP"] = info.Environment["TMP"] = Directory.CreateDirectory(Path.Combine(temp, "host")).FullName;
                foreach (string arg in new[] { address, room, "host", fixture }) info.ArgumentList.Add(arg);
                observer.Enable(info);
                if (!player.Start()) throw new InvalidOperationException("Unable to start the native host.");
                var output = player.StandardOutput.ReadToEndAsync();
                var error = observer.ReadAsync(player.StandardError);
                try
                {
                    // Host and guest are independent instances of the unmodified
                    // peer application. Wait for the first packet (Welcome) so
                    // the guest cannot race ahead of room creation.
                    while (observer.Count(receive) == 0)
                    {
                        if (player.WaitForExit(20))
                            throw new InvalidOperationException($"Host exited before the first packet: {error.Result}");
                        if (timer.Elapsed > TimeSpan.FromSeconds(60))
                            throw new TimeoutException("Native host did not receive the relay welcome.");
                    }
                    string guestTemp = Directory.CreateDirectory(Path.Combine(temp, "guest")).FullName;
                    string[] args = [address, room, "join", fixture];
                    var join = Run(Path.GetDirectoryName(managed ? dll : guest)!, guest,
                        managed ? [dll, .. args] : args, new() { ["TEMP"] = guestTemp, ["TMP"] = guestTemp },
                        expected: null, timeout: 350_000);
                    File.WriteAllText(log + "-join.txt", join.Output + join.Error);
                    if (!player.WaitForExit(30_000))
                        throw new TimeoutException($"Host stayed open after the guest exited. {join.Error}");
                    timer.Stop();
                    string stdout = output.Result.ReplaceLineEndings("\n");
                    if (player.ExitCode != 0 || join.Exit != 0 || join.Error.Length != 0 || join.Output != stdout)
                        throw new Exception($"Peer disagreement: host={player.ExitCode}, guest={join.Exit}. See {log}-*.txt.");
                    string[] lines = stdout.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    if (lines.Length != frames / 25 + 1 || lines[^1] != "PASS 2660 239D3D68")
                        throw new InvalidDataException($"Incomplete race or wrong final state: {log}");
                    for (int i = 1; i < lines.Length; ++i)
                        if (!Regex.IsMatch(lines[i - 1], $"^{i * 25} [0-9A-F]{{8}}$"))
                            throw new InvalidDataException("Missing checkpoint at tick " + i * 25);
                    var hits = ReadProfile(label, error.Result);
                    long ticks = hits.Where(p => p.Key.Contains(".RaceSession::Tick(", StringComparison.Ordinal)).Sum(p => p.Value);
                    if (ticks != frames || FileHash(fixture) != hash || FileHash(managed ? dll : guest) != guestHash)
                        throw new Exception($"Expected {frames} host ticks and unchanged inputs. Observed {ticks} ticks.");
                    Console.WriteLine($"PASS native-{target} / {label}: {lines.Length - 1} checkpoints, {lines[^1]}");
                    return new PeerRun("native-" + target, label, guestHash, hash, frames, lines.Length - 1,
                        lines[^1][^8..], timer.ElapsedMilliseconds);
                }
                finally
                {
                    if (!player.HasExited) player.Kill(true);
                    player.WaitForExit();
                    File.WriteAllText(log + "-host.txt", output.Result);
                    File.WriteAllText(log + "-host.profile.txt", error.Result);
                }
            });
        }

        var runs = new List<PeerRun> { RunPair(DesktopHost(other, required: true), true) };
        if (nativeGuest != null)
        {
            string guest = Path.Combine(nativeGuest, "native", Path.GetFileName(exe));
            WindowsImageAudit.CheckNativeImage(guest, other);
            using var report = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(nativeGuest, "verification.json")));
            var prior = report.RootElement;
            if (!prior.GetProperty("passed").GetBoolean() ||
                prior.GetProperty("target").GetString() != other ||
                prior.GetProperty("input").GetProperty("sha256").GetString() != FileHash(dll) ||
                prior.GetProperty("image").GetProperty("sha256").GetString() != FileHash(guest))
                throw new InvalidDataException($"Build and test the {other} peer from the same assembly first.");
            runs.Add(RunPair(guest, false));
        }
        return runs.ToArray();
    }
}
