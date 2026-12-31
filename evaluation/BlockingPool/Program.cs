using System.Diagnostics;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private sealed class OwnerContext : SynchronizationContext { }
    private static readonly AsyncLocal<int> Logical = new();

    private static async Task<bool> Resume(Task signal, int owner)
    {
        await signal.ConfigureAwait(false);
        if (SynchronizationContext.Current is OwnerContext || owner == Environment.CurrentManagedThreadId)
            return false;
        await Task.Yield();
        return Logical.Value == owner;
    }

    private static bool WaitFor(ref int value, int count, int timeout = 5000)
    {
        var clock = Stopwatch.StartNew();
        while (Volatile.Read(ref value) != count)
        {
            if (clock.ElapsedMilliseconds > timeout) return false;
            Thread.Sleep(1);
        }
        return true;
    }

    private static bool BlockWorkers(int count, bool timed)
    {
        int ready = 0, done = 0, passed = 0;
        var signal = new TaskCompletionSource<int>();
        for (int i = 0; i < count; i++)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var saved = SynchronizationContext.Current;
                try
                {
                    var context = new OwnerContext();
                    SynchronizationContext.SetSynchronizationContext(context);
                    int owner = Logical.Value = Environment.CurrentManagedThreadId;
                    var result = Resume(signal.Task, owner);
                    Interlocked.Increment(ref ready);
                    if (timed && !result.Wait(4000)) return;
                    if (result.GetAwaiter().GetResult() && Logical.Value == owner &&
                        SynchronizationContext.Current == context)
                        Interlocked.Increment(ref passed);
                }
                finally
                {
                    SynchronizationContext.SetSynchronizationContext(saved);
                    Interlocked.Increment(ref done);
                }
            });
        }

        // Release only after all continuations are registered. The main thread
        // does not pump Task waits while the workers are blocked.
        bool started = WaitFor(ref ready, count);
        signal.SetResult(1);
        return started && WaitFor(ref done, count) && passed == count;
    }

    private static bool MixedWaiters(int count)
    {
        // One worker is outside Task.Wait. It cannot release the others.
        using var released = new ManualResetEvent(false);
        var gate = new TaskCompletionSource<int>();
        int ready = 0, done = 0, resumed = 0;
        bool timedOut = false;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Interlocked.Increment(ref ready);
            timedOut = !released.WaitOne(3000);
            Interlocked.Increment(ref done);
        });
        for (int i = 1; i < count; ++i)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Interlocked.Increment(ref ready);
                gate.Task.GetAwaiter().GetResult();
                if (Interlocked.Increment(ref resumed) == count - 1) released.Set();
                Interlocked.Increment(ref done);
            });
        }
        bool started = WaitFor(ref ready, count);
        ThreadPool.QueueUserWorkItem(_ => gate.SetResult(1));
        return WaitFor(ref done, count) && started && !timedOut;
    }

    private static int Nested(int depth)
    {
        if (depth == 0) return Logical.Value;
        return Task.Run(() => Nested(depth - 1)).GetAwaiter().GetResult() + 1;
    }

    private static bool WaitHandleWorkers(int count)
    {
        using var release = new ManualResetEvent(false);
        int ready = 0, done = 0, timeouts = 0;
        // No Task waits, timers or outside callbacks can help. Queue another
        // blocking job before the releaser so one spare worker is insufficient.
        for (int i = 0; i < count + 1; ++i)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                Interlocked.Increment(ref ready);
                if (!release.WaitOne(90000)) Interlocked.Increment(ref timeouts);
                Interlocked.Increment(ref done);
            });
        }
        bool started = WaitFor(ref ready, count + 1, 30000);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            release.Set();
            Interlocked.Increment(ref done);
        });
        bool completed = WaitFor(ref done, count + 2, 30000);
        if (!completed)
        {
            release.Set();
            WaitFor(ref done, count + 2);
        }
        return started && completed && timeouts == 0;
    }

    private static int Main(string[] args)
    {
        int processors = Environment.ProcessorCount;
        if (args.Length != 0 && processors != int.Parse(args[0]))
            throw new Exception($"Expected {args[0]} processors, saw {processors}");
        int count = Math.Min(processors, 32);
        if (count > 1 && !MixedWaiters(count)) return 3;
        if (!BlockWorkers(count, false) || !BlockWorkers(count, true)) return 1;
        if (!WaitHandleWorkers(count) || !WaitHandleWorkers(count)) return 4;
        Logical.Value = 17;
        var nested = Task.Run(() => Nested(3));
        if (!nested.Wait(5000) || nested.Result != 20) return 2;
        Console.WriteLine("pending and timed waits, nested workers");
        return 0;
    }
}
