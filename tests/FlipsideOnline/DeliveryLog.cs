#if FLIPSIDE_LATENCY
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Diagnostics;

internal static partial class OnlineChecks
{
    internal static void CheckLatency(Uri endpoint, int rtt) =>
        RunLinkScenario(endpoint, rtt, new ConcurrentDictionary<(int, bool, int), DeliverySample>());

    // The native client and managed proxy share the Windows performance
    // counter. Request a snapshot only after both seats finish measuring.
    private static void ReadDeliveries(ConcurrentDictionary<(int, bool, int), DeliverySample> deliveries, int rtt)
    {
        string root = Path.GetTempPath();
        string file = Path.Combine(root, "packets.bin");
        using (new FileStream(Path.Combine(root, "capture.ready"), FileMode.CreateNew, FileAccess.Write)) { }
        var timer = Stopwatch.StartNew();
        while (!File.Exists(file))
        {
            if (timer.ElapsedMilliseconds > 10000) throw new TimeoutException("Missing proxy timestamps.");
            Thread.Sleep(5);
        }
        byte[] bytes = File.ReadAllBytes(file);
        int Word(int i) => BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(i));
        long Time(int i) => BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(i));
        if (bytes.Length < 24 || Time(0) != Stopwatch.Frequency || Word(8) != rtt ||
            Word(12) != LinkSeed || Word(16) != (rtt == 0 ? 0 : LinkJitter) ||
            Word(20) <= 0 || 24L + 32L * Word(20) != bytes.Length)
            throw new InvalidDataException("Invalid packet snapshot header.");
        for (int i = 24; i < bytes.Length; i += 32)
        {
            var sample = new DeliverySample(Word(i + 12), Time(i + 16), Time(i + 24));
            if (Word(i) is < 0 or > 1 || Word(i + 4) is < 0 or > 1 || sample.Arrived > sample.Sent ||
                !deliveries.TryAdd((Word(i), Word(i + 4) != 0, Word(i + 8)), sample))
                throw new InvalidDataException("Invalid or duplicate packet snapshot entry.");
        }
    }
}
#endif
