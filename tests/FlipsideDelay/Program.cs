using System.Collections.Concurrent;
using System.Diagnostics;
using Flipside.Network;

// Test infrastructure only. Neither the ASP.NET relay nor the artificial
// delay scheduler is part of the client translated to C++.
if (args.Length != 2 || !int.TryParse(args[0], out int port) || port is < 1 or > 65535 ||
    !int.TryParse(args[1], out int rtt) || rtt is not (0 or 50 or 100 or 200)) return 2;

const int seed = 40193;
int jitter = rtt == 0 ? 0 : 12;
var samples = new ConcurrentDictionary<(int Seat, bool Upstream, int Tick), (int Input, long Arrived, long Sent)>();
await using var proxy = await DelayedRelay.Start(new Uri($"ws://127.0.0.1:{port}/race"), rtt, jitter, seed,
    (seat, upstream, packet, arrived, sent) =>
    {
        if (packet.Kind == (upstream ? PacketKind.Input : PacketKind.Frame))
            samples[(seat, upstream, packet.Tick)] = (packet.First, arrived, sent);
    });
Console.WriteLine($"Listening on http://127.0.0.1:{proxy.Endpoint.Port}");
string root = Path.GetTempPath();
string temp = Path.Combine(root, "packets.tmp");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
while (!File.Exists(Path.Combine(root, "capture.ready"))) await Task.Delay(25, timeout.Token);
var snapshot = samples.ToArray();
using (var writer = new BinaryWriter(new FileStream(temp, FileMode.CreateNew, FileAccess.Write)))
{
    writer.Write(Stopwatch.Frequency);
    writer.Write(rtt);
    writer.Write(seed);
    writer.Write(jitter);
    writer.Write(snapshot.Length);
    foreach (var (key, value) in snapshot)
    {
        writer.Write(key.Seat);
        writer.Write(key.Upstream ? 1 : 0);
        writer.Write(key.Tick);
        writer.Write(value.Input);
        writer.Write(value.Arrived);
        writer.Write(value.Sent);
    }
}
File.Move(temp, Path.Combine(root, "packets.bin"));
return 0;
