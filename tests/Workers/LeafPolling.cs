internal static class LeafPolling
{
    private sealed class Flag { public int Value; }

    private static int Advance(int count) => count + 1;

    private static bool Spin(Flag flag)
    {
        // The volatile read lowers to an intrinsic. Advance is the only
        // managed call in the loop, so its checkpoint must survive inlining.
        int count = 0;
        while (Volatile.Read(ref flag.Value) == 0 && count < 100_000_000)
            count = Advance(count);
        return Volatile.Read(ref flag.Value) != 0;
    }

    internal static int Run()
    {
        using var ready = new AutoResetEvent(false);
        using var start = new AutoResetEvent(false);
        var flag = new Flag();
        var publisher = new Thread(() =>
        {
            ready.Set();
            if (start.WaitOne(5000)) Volatile.Write(ref flag.Value, 1);
        });
        publisher.Start();
        if (!ready.WaitOne(5000)) return 3;
        start.Set();
        // Join itself releases the heap gate. Observe progress before joining.
        bool advanced = Spin(flag);
        if (!publisher.Join(5000)) return 4;
        return advanced ? 0 : 5;
    }
}
