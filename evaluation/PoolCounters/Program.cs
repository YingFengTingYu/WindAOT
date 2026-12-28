static class Program
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static void Eventually(Func<bool> condition, string detail)
    {
        for (int i = 0; i < 4000; i++)
        {
            if (condition()) return;
            Thread.Sleep(1);
        }
        throw new Exception(detail);
    }

    static void Main()
    {
        long completed = ThreadPool.CompletedWorkItemCount;
        using var finished = new CountdownEvent(12);
        for (int i = 0; i < 12; i++)
            ThreadPool.QueueUserWorkItem(_ => finished.Signal());
        Check(finished.Wait(5000), "worker timeout");
        Eventually(() => ThreadPool.CompletedWorkItemCount >= completed + 12, "completed work");
        Check(ThreadPool.ThreadCount > 0 && ThreadPool.PendingWorkItemCount >= 0, "worker counters");
        Console.WriteLine("Pool counters passed");

        long before = Timer.ActiveCount;
        using var ready = new ManualResetEvent(false);
        var local = new AsyncLocal<int> { Value = 71 };
        int observed = -1;
        using var timer = new Timer(_ =>
        {
            observed = local.Value;
            local.Value = 59;
            ready.Set();
        }, null, -1, -1);
        local.Value = 86;
        Check(Timer.ActiveCount == before, "idle timer");
        Check(timer.Change(60000, 1000) && Timer.ActiveCount == before + 1, "arm timer");
        Check(timer.Change(50000, 1000) && Timer.ActiveCount == before + 1, "rearm");
        Check(timer.Change(-1, -1) && Timer.ActiveCount == before, "disable");
        Check(timer.Change(5, -1) && ready.WaitOne(5000), "fire");
        Check(observed == 71 && local.Value == 86, "timer context");
        Eventually(() => Timer.ActiveCount == before, "one shot");
        using (var source = new CancellationTokenSource())
        {
            source.CancelAfter(60000);
            Check(Timer.ActiveCount == before + 1, "cancellation timer");
            source.CancelAfter(30000);
            var delay = Task.Delay(60000, source.Token);
            Check(Timer.ActiveCount == before + 2, "delay timer");
            source.Cancel();
            try { delay.GetAwaiter().GetResult(); throw new Exception("not canceled"); }
            catch (OperationCanceledException) { }
        }
        Eventually(() => Timer.ActiveCount == before, "cancellation cleanup");
        Console.WriteLine("Timer accounting and context passed");
    }
}
