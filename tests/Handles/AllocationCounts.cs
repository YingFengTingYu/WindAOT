using System.Runtime.CompilerServices;

internal static class AllocationCounts
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Allocate(int length)
    {
        long start = GC.GetAllocatedBytesForCurrentThread();
        var buffer = new byte[length];
        buffer[0] = 42;
        long delta = GC.GetAllocatedBytesForCurrentThread() - start;
        GC.KeepAlive(buffer);
        return delta;
    }

    internal static void Check()
    {
        long first = Allocate(91);
        long beforeGc = GC.GetAllocatedBytesForCurrentThread();
        GC.Collect();
        if (GC.GetAllocatedBytesForCurrentThread() < beforeGc || first < 91 || Allocate(91) < 91)
            throw new Exception("Reclaiming or reusing an object lost allocation accounting.");

        const int length = 1024 * 1024;
        long worker = 0;
        var thread = new Thread(() => worker = Allocate(length));
        long before = GC.GetTotalAllocatedBytes(true);
        long local = GC.GetAllocatedBytesForCurrentThread();
        thread.Start();
        if (!thread.Join(5000)) throw new TimeoutException();
        long own = GC.GetAllocatedBytesForCurrentThread() - local;
        long total = GC.GetTotalAllocatedBytes(true) - before;
        if (worker < length || own < 0 || own >= length || total < worker || GC.GetTotalAllocatedBytes() < length)
            throw new Exception("Per-thread and process allocation counts disagree.");
        Console.WriteLine("allocation counts ok");
    }
}
