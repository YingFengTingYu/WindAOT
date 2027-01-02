using System;
using System.Diagnostics.Tracing;
using System.Threading;

internal static class Program
{
    private const int Workers = 4;
    private const int PerWorker = 64;

    private static string ProviderName(int id) => "WindAOT-Identity-" + id;

    private static EventSourceSettings Flags(int id) =>
        EventSourceSettings.EtwSelfDescribingEventFormat |
        ((id & 1) == 0 ? EventSourceSettings.Default : EventSourceSettings.ThrowOnEventWriteErrors);

    private sealed class Provider : EventSource
    {
        internal Provider(int id) : base(ProviderName(id), Flags(id)) { }
    }

    private static bool Matches(Provider source, int id, Guid expected) =>
        source.Name == ProviderName(id) && source.Settings == Flags(id) &&
        expected != Guid.Empty && source.Guid == expected;

    private static int Main()
    {
        // CoreCLR's GUID for WindAOT-Identity-0. Keep reading the oldest
        // row while other threads force growth of the identity table.
        var expected = new Guid("b56e457b-d2f2-5151-00d2-7fb2de582894");
        using var anchor = new Provider(0);
        if (!Matches(anchor, 0, expected)) return 1;
        var providers = new Provider[Workers * PerWorker];
        var guids = new Guid[providers.Length];
        using var start = new ManualResetEvent(false);
        var threads = new Thread[Workers];
        int ready = 0, errors = 0;
        for (int i = 0; i < Workers; i++)
        {
            int worker = i;
            threads[i] = new Thread(() =>
            {
                if (Interlocked.Increment(ref ready) == Workers) start.Set();
                if (!start.WaitOne(15000)) { Interlocked.Increment(ref errors); return; }
                for (int j = worker; j < providers.Length; j += Workers)
                {
                    var source = new Provider(j + 1);
                    providers[j] = source;
                    guids[j] = source.Guid;
                    if (!Matches(source, j + 1, guids[j]) || !Matches(anchor, 0, expected))
                        Interlocked.Increment(ref errors);
                }
            });
            threads[i].Start();
        }
        foreach (Thread thread in threads)
            if (!thread.Join(30000)) return 2;
        if (errors != 0) return 3;
        GC.Collect();
        if (!Matches(anchor, 0, expected)) return 4;
        for (int i = 0; i < providers.Length; i++)
        {
            if (!Matches(providers[i], i + 1, guids[i]) || guids[i] == expected) return 5;
            for (int j = 0; j < i; j++)
                if (guids[i] == guids[j]) return 6;
            providers[i].Dispose();
        }
        Console.WriteLine("PASS EventSource identity 4 workers 257 providers");
        return 0;
    }
}
