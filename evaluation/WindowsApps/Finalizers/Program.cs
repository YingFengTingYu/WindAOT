using System;
using System.Threading;

internal static class Program
{
    private const int Workers = 4;
    private const int Groups = 12;
    private static int ready, go, unexpected, completed;

    private sealed class Item(bool expected)
    {
        ~Item()
        {
            if (expected) Interlocked.Increment(ref completed);
            else Interlocked.Increment(ref unexpected);
        }
    }

    private static void Allocate()
    {
        Interlocked.Increment(ref ready);
        while (Volatile.Read(ref go) == 0) Thread.Yield();
        for (int i = 0; i < Groups; i++)
        {
            var ordinary = new Item(true);
            var skipped = new Item(false);
            var restored = new Item(true);
            GC.SuppressFinalize(skipped);
            GC.SuppressFinalize(restored);
            GC.ReRegisterForFinalize(restored);
            GC.KeepAlive(ordinary);
        }
    }

    private static int Main()
    {
        // Race first registration, then let all allocating threads exit so
        // their expired stack slots cannot keep conservative GC roots alive.
        var threads = new Thread[Workers];
        for (int i = 0; i < threads.Length; i++)
        {
            threads[i] = new Thread(Allocate);
            threads[i].Start();
        }
        while (Volatile.Read(ref ready) != Workers) Thread.Yield();
        Volatile.Write(ref go, 1);
        foreach (Thread thread in threads) thread.Join();
        const int target = Workers * Groups * 2;
        for (int i = 0; i < 6; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Console.WriteLine(Volatile.Read(ref completed));
        Console.WriteLine(Volatile.Read(ref unexpected));
        if (completed != target || unexpected != 0) return 1;
        Console.WriteLine("PASS WindowsFinalizers");
        return 0;
    }
}
