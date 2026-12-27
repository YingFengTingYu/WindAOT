namespace Dn2Cpp.Evaluation;

internal static class ThreadPoolIdentity
{
    internal static void Run()
    {
        Check(Thread.CurrentThread, false);
        CheckOrdinary(false);
        CheckOrdinary(true);

        var queued = new TaskCompletionSource<Thread>();
        ThreadPool.QueueUserWorkItem(_ => queued.SetResult(Thread.CurrentThread));
        if (!queued.Task.Wait(5000)) throw new TimeoutException();
        GC.Collect();
        Check(queued.Task.Result, true);

        var job = Task.Run(() => Thread.CurrentThread);
        if (!job.Wait(5000)) throw new TimeoutException();
        Check(job.Result, true);
        Console.WriteLine("thread pool identity");
    }

    private static void CheckOrdinary(bool background)
    {
        bool? during = null;
        var thread = new Thread(() => { during = Thread.CurrentThread.IsThreadPoolThread; });
        thread.IsBackground = background;
        Check(thread, false);
        thread.Start();
        if (!thread.Join(5000) || during != false) throw new InvalidOperationException("ordinary thread");
        try { _ = thread.IsThreadPoolThread; }
        catch (ThreadStateException) { return; }
        throw new InvalidOperationException("stopped thread");
    }

    private static void Check(Thread thread, bool member)
    {
        if (thread.IsThreadPoolThread != member || (member && !thread.IsBackground))
            throw new InvalidOperationException("thread pool membership");
    }
}
