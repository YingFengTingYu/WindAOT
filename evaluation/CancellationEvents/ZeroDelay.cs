static partial class Program
{
    static void AlreadyCanceled(CancellationTokenSource source)
    {
        using (source)
        {
            int owner = Environment.CurrentManagedThreadId, thread = -1;
            Check(source.IsCancellationRequested && !source.TryReset(), "zero constructor state");
            using var registration = source.Token.Register(() => thread = Environment.CurrentManagedThreadId);
            Check(thread == owner && source.Token.WaitHandle.WaitOne(0), "zero constructor registration");
        }
    }

    static void QueuedZero(TimeSpan? delay, bool rearm)
    {
        using var source = new CancellationTokenSource();
        using var entered = new ManualResetEvent(false);
        using var release = new ManualResetEvent(false);
        using var finished = new ManualResetEvent(false);
        var handle = source.Token.WaitHandle;
        int owner = Environment.CurrentManagedThreadId, worker = -1, calls = 0;
        bool canceled = false, resumed = false;
        using var registration = source.Token.Register(() =>
        {
            worker = Environment.CurrentManagedThreadId;
            calls++;
            source.CancelAfter(0);
            source.Cancel();
            canceled = handle.WaitOne(0) && !source.TryReset();
            entered.Set();
            // A synchronous implementation must fail immediately rather than
            // deadlock waiting for its own caller to release this gate.
            if (worker != owner) resumed = release.WaitOne(5000);
            finished.Set();
        });

        if (rearm) source.CancelAfter(60000);
        if (delay.HasValue) source.CancelAfter(delay.Value);
        else source.CancelAfter(0);
        // The callback can start before or after CancelAfter returns. It must
        // run independently of this call stack and observe the canceled token.
        bool queued = entered.WaitOne(5000) && !finished.WaitOne(0);
        release.Set();
        Check(finished.WaitOne(5000) && queued && worker != owner && resumed
            && canceled && calls == 1 && !registration.Unregister(), "queued zero cancellation");
    }

    static void ResetRace()
    {
        using var source = new CancellationTokenSource();
        using var finished = new ManualResetEvent(false);
        var token = source.Token;
        var handle = token.WaitHandle;
        int calls = 0;
        using var stale = token.Register(() =>
        {
            calls++;
            finished.Set();
        });
        source.CancelAfter(0);
        if (source.TryReset())
        {
            Check(!token.IsCancellationRequested && !handle.WaitOne(0) && !stale.Unregister(), "reset won");
            int owner = Environment.CurrentManagedThreadId, worker = -1;
            using var fresh = token.Register(() => worker = Environment.CurrentManagedThreadId);
            source.Cancel();
            Check(worker == owner && calls == 0 && !finished.WaitOne(0), "no stale timer or registration");
        }
        else
        {
            Check(finished.WaitOne(5000) && calls == 1 && handle.WaitOne(0)
                && token.IsCancellationRequested && !source.TryReset(), "timer won");
        }
    }

    static void ZeroDelays()
    {
        long baseline = Timer.ActiveCount;
        AlreadyCanceled(new CancellationTokenSource(0));
        AlreadyCanceled(new CancellationTokenSource(TimeSpan.Zero));
        AlreadyCanceled(new CancellationTokenSource(TimeSpan.Zero, TimeProvider.System));
        AlreadyCanceled(new Delayed(0));
        AlreadyCanceled(new Delayed(TimeSpan.Zero));
        QueuedZero(null, rearm: false);
        QueuedZero(TimeSpan.Zero, rearm: true);
        QueuedZero(TimeSpan.FromTicks(9999), rearm: false);
        QueuedZero(TimeSpan.FromTicks(-9999), rearm: true);
        using (var small = new CancellationTokenSource(TimeSpan.FromTicks(1)))
            Check(small.Token.WaitHandle.WaitOne(5000), "fractional constructor");
        using (var disarmed = new Delayed(int.MaxValue))
        {
            disarmed.CancelAfter(TimeSpan.FromTicks(-19999));
            Check(Timer.ActiveCount == baseline && disarmed.TryReset(), "truncate to infinite");
        }
        using (var large = new CancellationTokenSource(TimeSpan.FromTicks(42949672949999L)))
            Check(large.TryReset(), "largest truncated delay");
        try { using var invalid = new Delayed(TimeSpan.FromTicks(-20000)); throw new Exception("negative delay"); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "delay", "TimeSpan parameter"); }
        try { using var invalid = new CancellationTokenSource(int.MinValue); throw new Exception("negative int"); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "millisecondsDelay", "Int32 parameter"); }
        for (int i = 0; i < 16; ++i) ResetRace();
        Check(Timer.ActiveCount == baseline, "timer count after reset race");
        Console.WriteLine("Queued cancellation and reset passed");
    }
}
