using System.Runtime.CompilerServices;

internal static class LeafPolling
{
    private sealed class Flag { public int Value; }

    private static int Advance(int count) => count + 1;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Published(int value) => value != 0;

    private static bool Spin(Flag flag)
    {
        // The volatile read lowers to an intrinsic. Advance is the only
        // managed call in the loop. Inlining it must still allow progress.
        int count = 0;
        while (Volatile.Read(ref flag.Value) == 0 && count < 100_000_000)
            count = Advance(count);
        // Take the snapshot before entering a method that can yield the heap lock.
        return Published(Volatile.Read(ref flag.Value));
    }

    private static bool SpinWithoutCalls(Flag flag)
    {
        // Volatile.Read is an intrinsic. No managed method is entered while
        // this loop waits for the other thread to acquire the heap gate.
        for (int i = 0; i < 100_000_000; i++)
            if (Volatile.Read(ref flag.Value) != 0) return true;
        return false;
    }

    internal static int Run()
    {
        int first = Test(false);
        return first == 0 ? Test(true) : first;
    }

    private static int Test(bool noCalls)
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
        bool advanced = noCalls ? SpinWithoutCalls(flag) : Spin(flag);
        if (!publisher.Join(5000)) return 4;
        return advanced ? 0 : noCalls ? 6 : 5;
    }
}
