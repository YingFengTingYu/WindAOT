static class Program
{
    private static readonly AsyncLocal<int> Local = new();

    private static void ExpectRangeError(Action action)
    {
        try { action(); }
        catch (ArgumentOutOfRangeException) { return; }
        throw new Exception("invalid timeout accepted");
    }

    static void Main()
    {
        // In a shared host the previous idle WaitThread's change event has
        // become unreachable. Collect it before sampling native handle counts.
        GC.Collect();
        GC.WaitForPendingFinalizers();
        using var start = new AutoResetEvent(false);
        using var done = new AutoResetEvent(false);
        using var removed = new AutoResetEvent(false);
        Local.Value = 7;
        int count = 0;
        var handle = ThreadPool.RegisterWaitForSingleObject(start, (state, timeout) =>
        {
            if (timeout || state != done || Local.Value != 7 || !Thread.CurrentThread.IsThreadPoolThread)
                throw new Exception("registered callback");
            Local.Value = 9;
            Interlocked.Increment(ref count);
            done.Set();
        }, done, TimeSpan.FromSeconds(30), false);
        Local.Value = 5;
        for (int i = 0; i < 3; ++i)
        {
            start.Set();
            if (!done.WaitOne(10000)) throw new Exception("repeat");
        }
        if (!handle.Unregister(removed) || !removed.WaitOne(10000) || handle.Unregister(null) || count != 3)
            throw new Exception("unregister");
        var once = ThreadPool.UnsafeRegisterWaitForSingleObject(start, (_, timeout) =>
        {
            if (!timeout || Local.Value != 0) throw new Exception("unsafe timeout");
            done.Set();
        }, null, 10, true);
        if (!done.WaitOne(10000) || !once.Unregister(removed) || !removed.WaitOne(10000) || Local.Value != 5)
            throw new Exception("one shot");
        using var semaphore = new Semaphore(0, 1);
        WaitOrTimerCallback callback = (_, timeout) =>
        {
            if (timeout) throw new Exception("semaphore timed out");
            done.Set();
        };
        ExpectRangeError(() => ThreadPool.RegisterWaitForSingleObject(start, callback, null, -2L, true));
        ExpectRangeError(() => ThreadPool.UnsafeRegisterWaitForSingleObject(start, callback, null, uint.MaxValue - 1, true));
        var acquired = ThreadPool.RegisterWaitForSingleObject(semaphore, callback, null, uint.MaxValue, true);
        semaphore.Release();
        if (!done.WaitOne(10000) || !acquired.Unregister(removed) || !removed.WaitOne(10000) || semaphore.WaitOne(0))
            throw new Exception("semaphore registration");
        Console.WriteLine("Wait callback context, repeat, timeout and removal passed");
    }
}
