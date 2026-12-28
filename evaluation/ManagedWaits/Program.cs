static class Program
{
    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason);
    }

    static async Task Canceled(Task task, CancellationToken expected)
    {
        try { await task; throw new Exception("not canceled"); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == expected, "wrong token"); }
    }

    static async Task Main()
    {
        using var gate = new SemaphoreSlim(0, 2);
        using var cts = new CancellationTokenSource();
        var handle = gate.AvailableWaitHandle;
        Check(!handle.WaitOne(0), "empty");
        Check(!await gate.WaitAsync(TimeSpan.Zero) && !await gate.WaitAsync(TimeSpan.FromMilliseconds(2)), "timeout");
        try { _ = gate.WaitAsync(TimeSpan.FromMilliseconds(-2)); throw new Exception("bad timeout"); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "timeout", "timeout parameter"); }
        var longWait = gate.WaitAsync(TimeSpan.FromDays(30));
        Check(!longWait.IsCompleted, "large timeout");
        Check(gate.Release() == 0 && await longWait && !handle.WaitOne(0), "long wait released");
        var head = gate.WaitAsync(cts.Token);
        var tail = gate.WaitAsync(-1, CancellationToken.None);
        cts.Cancel();
        await Canceled(head, cts.Token);
        Check(!tail.IsCompleted && gate.Release() == 0 && await tail, "canceled head");
        Check(gate.Release(2) == 0 && handle.WaitOne(0), "released");
        await Canceled(gate.WaitAsync(TimeSpan.Zero, cts.Token), cts.Token);
        Check(gate.CurrentCount == 2 && gate.Wait(0) && await gate.WaitAsync(0) && !handle.WaitOne(0), "accounting");
        for (int i = 0; i < 16; i++)
        {
            using var race = new CancellationTokenSource();
            var task = gate.WaitAsync(TimeSpan.FromSeconds(5), race.Token);
            Task release = Task.Run(() => { gate.Release(); });
            race.Cancel();
            await release;
            try
            {
                Check(await task && gate.CurrentCount == 0, "extra permit");
            }
            catch (OperationCanceledException e)
            {
                Check(e.CancellationToken == race.Token && gate.Wait(0) && gate.CurrentCount == 0, "lost permit");
            }
        }
        Console.WriteLine("Semaphore waits passed");

        using var manual = new ManualResetEventSlim();
        WaitHandle lazy = manual.WaitHandle;
        Check(ReferenceEquals(lazy, manual.WaitHandle) && !lazy.WaitOne(0), "manual handle");
        manual.Set();
        Check(lazy.WaitOne(0) && manual.Wait(0), "manual set");
        manual.Reset();
        Check(!manual.Wait(TimeSpan.Zero) && !lazy.WaitOne(0), "manual reset");
        try { manual.Wait(cts.Token); throw new Exception("manual cancellation"); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == cts.Token, "manual token"); }
        using var counter = new CountdownEvent(2);
        var changed = counter.WaitHandle;
        Check(!counter.Signal() && !changed.WaitOne(0), "not yet");
        Check(counter.Signal() && changed.WaitOne(0) && !counter.TryAddCount(), "counted down");
        counter.Reset(1);
        Check(!changed.WaitOne(0) && counter.CurrentCount == 1, "reset");
        var signal = Task.Run(() => counter.Signal());
        Check(counter.Wait(5000) && await signal && changed.WaitOne(0), "foreign signal");
        counter.Dispose();
        try { _ = counter.WaitHandle; throw new Exception("disposed"); }
        catch (ObjectDisposedException) { }
        Console.WriteLine("Reset and countdown events passed");

        var mutex = new System.Threading.Lock();
#pragma warning disable CS9216 // Exercise the monitor on this same object deliberately.
        var monitor = (object)mutex;
#pragma warning restore CS9216
        using var entering = new ManualResetEventSlim();
        Task waiter;
        using (mutex.EnterScope())
        {
            long before = Monitor.LockContentionCount;
            waiter = Task.Run(() =>
            {
                // A Monitor and a Lock on the same reference have independent owners.
                lock (monitor) entering.Set();
                using (mutex.EnterScope()) Check(mutex.IsHeldByCurrentThread, "owner");
            });
            Check(entering.Wait(5000), "independent monitor");
            int remaining = 2000;
            while (Monitor.LockContentionCount == before && --remaining > 0) Thread.Sleep(1);
            Check(Monitor.LockContentionCount > before && !waiter.IsCompleted, "contended lock");
        }
        await waiter;
        Console.WriteLine("Lock ownership passed");
    }
}
