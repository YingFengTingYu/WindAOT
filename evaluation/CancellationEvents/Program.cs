static partial class Program
{
    static void Check(bool condition, string reason)
    {
        if (!condition) throw new Exception(reason);
    }

    static void Disposed(Action action)
    {
        try { action(); throw new Exception("not disposed"); }
        catch (ObjectDisposedException) { }
    }

    static void Main()
    {
        ZeroDelays();
        ResetSources();
        CustomClocks.Run();
        var none = CancellationToken.None.WaitHandle;
        Check(none is ManualResetEvent && !none.WaitOne(0) && ReferenceEquals(none, default(CancellationToken).WaitHandle),
            "shared none");
        Check(new CancellationToken(true).WaitHandle.WaitOne(0), "pre-canceled");
        using (var empty = new CancellationTokenSource())
        {
            Check(ReferenceEquals(empty.CancelAsync(), Task.CompletedTask), "completed fast path");
            Check(empty.Token.WaitHandle.WaitOne(0), "late handle");
        }
        using (var source = new CancellationTokenSource())
        using (var entered = new ManualResetEventSlim())
        using (var release = new ManualResetEventSlim())
        using (var disposing = new ManualResetEventSlim())
        {
            CancellationToken token = source.Token;
            WaitHandle handle = token.WaitHandle;
            Check(handle is ManualResetEvent && ReferenceEquals(handle, source.Token.WaitHandle) && !handle.WaitOne(0),
                "stable unrequested event");
            int order = 0;
            using var oldest = token.Register(() => order = order * 10 + 1);
            using var removed = token.Register(() => throw new Exception("removed callback ran"));
            CancellationTokenRegistration self = default;
            self = token.Register(() => { self.Dispose(); order = order * 10 + 2; });
            var blocking = token.Register(() =>
            {
                Check(handle.WaitOne(0) && token.IsCancellationRequested, "published before callback");
                Check(Thread.CurrentThread.IsThreadPoolThread && TaskScheduler.Current == TaskScheduler.Default, "callback thread");
                entered.Set();
                if (!release.Wait(10000)) throw new TimeoutException();
                order = 3;
            });
            Task notification = source.CancelAsync();
            try
            {
                Check(token.IsCancellationRequested && handle.WaitOne(0), "synchronous signal");
                Check(entered.Wait(5000) && !notification.IsCompleted && ReferenceEquals(notification.AsyncState, source), "in flight");
                Check(!source.TryReset(), "cannot reset in-flight cancellation");
                Check(ReferenceEquals(source.CancelAsync(), Task.CompletedTask), "second requester");
                Check(removed.Unregister() && !removed.Unregister(), "withdraw pending");
                int immediate = 0;
                using var late = token.Register(() => ++immediate);
                Check(immediate == 1, "late registration");
                var waiter = Task.Run(() => { disposing.Set(); blocking.Dispose(); });
                Check(disposing.Wait(5000) && !waiter.Wait(15), "early disposal");
                GC.Collect();
                release.Set();
                Check(waiter.Wait(5000), "disposal did not finish");
            }
            finally { release.Set(); }
            notification.GetAwaiter().GetResult();
            Check(order == 321 && handle.WaitOne(0), "callback order");
        }
        Console.WriteLine("Asynchronous cancellation passed");

        using (var faulted = new CancellationTokenSource())
        {
            using var a = faulted.Token.Register(() => throw new ArgumentException("first"));
            using var b = faulted.Token.Register(() => throw new InvalidOperationException("second"));
            var failed = faulted.CancelAsync();
            try { failed.GetAwaiter().GetResult(); throw new Exception("not faulted"); }
            catch (AggregateException e)
            {
                Check(failed.IsFaulted && e.InnerExceptions.Count == 2
                    && e.InnerExceptions[0].Message == "second" && e.InnerExceptions[1].Message == "first", "fault order");
            }
        }

        var dead = new CancellationTokenSource();
        var oldToken = dead.Token;
        var before = oldToken.WaitHandle;
        dead.Dispose();
        Disposed(() => _ = oldToken.WaitHandle);
        Disposed(() => _ = before.WaitOne(0));
        Disposed(() => _ = dead.Token);
        Disposed(() => dead.Cancel());
        var disposedTask = dead.CancelAsync();
        Check(disposedTask.IsFaulted, "disposed task");
        try { disposedTask.GetAwaiter().GetResult(); throw new Exception("no task error"); }
        catch (ObjectDisposedException e) { Check(e.ObjectName == typeof(CancellationTokenSource).FullName, "disposed name"); }
        Console.WriteLine("Fault and disposal passed");

        for (int i = 0; i < 24; i++)
        {
            using var parent = new CancellationTokenSource();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
            var token = linked.Token;
            var a = Task.Run(() => token.WaitHandle);
            var b = Task.Run(() => token.WaitHandle);
            parent.CancelAsync().GetAwaiter().GetResult();
            Check(ReferenceEquals(a.Result, b.Result) && a.Result.WaitOne(0), "publish race");
        }
        Console.WriteLine("Event creation races passed");
    }
}
