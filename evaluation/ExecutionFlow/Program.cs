static class Program
{
    static readonly AsyncLocal<int> Slot = new();
    static readonly AsyncLocal<string?> Other = new();

    static void Check(bool ok, string reason)
    {
        if (!ok) throw new Exception(reason + " at " + Slot.Value);
    }

    static async Task<int> Child(int value, Task gate)
    {
        Check(Slot.Value == 10, "parent");
        Slot.Value = value;
        Other.Value = "child";
        await gate.ConfigureAwait(false);
        await Task.Yield();
        GC.Collect();
        Check(Other.Value == "child", "flowed reference");
        return Slot.Value;
    }

    static int ThreadValue(bool safe)
    {
        int seen = -1;
        var thread = new Thread(() => { seen = Slot.Value; Slot.Value = 77; });
        Slot.Value = 26;
        if (safe) thread.Start(); else thread.UnsafeStart();
        Check(thread.Join(5000) && Slot.Value == 26, "thread");
        Slot.Value = 10;
        return seen;
    }

    static int QueueValue(bool safe, bool generic)
    {
        var result = new TaskCompletionSource<int>();
        void Action(int offset)
        {
            int seen = Slot.Value;
            Slot.Value = 99;
            result.SetResult(offset + seen);
        }
        if (generic)
        {
            if (safe) ThreadPool.QueueUserWorkItem<int>(Action, 3, false);
            else ThreadPool.UnsafeQueueUserWorkItem<int>(Action, 3, false);
        }
        else if (safe) ThreadPool.QueueUserWorkItem(_ => Action(0));
        else ThreadPool.UnsafeQueueUserWorkItem(_ => Action(0), null);
        return result.Task.WaitAsync(TimeSpan.FromSeconds(5)).GetAwaiter().GetResult();
    }

    static void Main()
    {
        Slot.Value = 10;
        Other.Value = "parent";
        var original = ExecutionContext.Capture()!;
        Check(original != null && !ExecutionContext.IsFlowSuppressed(), "capture");
        Slot.Value = 20;
        var sync = new SynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(sync);
        try
        {
            ExecutionContext.Run(original!, state =>
            {
                Check(Slot.Value == 10 && state == sync && SynchronizationContext.Current == sync, "run");
                SynchronizationContext.SetSynchronizationContext(null);
                Slot.Value = 30;
                throw new ArgumentException("test");
            }, sync);
            throw new Exception("missing exception");
        }
        catch (ArgumentException e) { Check(e.Message == "test", "exception"); }
        Check(Slot.Value == 20 && SynchronizationContext.Current == sync, "restore on exception");
        SynchronizationContext.SetSynchronizationContext(null);
        ExecutionContext.Restore(original!);
        Check(Slot.Value == 10, "restore");
        using (ExecutionContext.SuppressFlow())
        {
            Check(ExecutionContext.Capture() == null && ExecutionContext.IsFlowSuppressed() && Slot.Value == 10, "suppression");
            Check(Task.Run(() => Slot.Value).Result == 0, "suppressed pool");
        }
        Check(!ExecutionContext.IsFlowSuppressed() && Slot.Value == 10, "undo");
        Console.WriteLine("Capture and restore passed");

        Check(ThreadValue(true) == 26 && ThreadValue(false) == 0, "start boundary");
        Check(QueueValue(true, false) == 10 && QueueValue(false, false) == 0, "pool");
        Check(QueueValue(true, true) == 13 && QueueValue(false, true) == 3, "generic pool");
        var cold = new Task<int>(() => Slot.Value);
        var source = new TaskCompletionSource();
        var cont = source.Task.ContinueWith(_ => Slot.Value);
        var unwrap = Task.Run(async () => { await Task.Yield(); return Slot.Value; });
        Slot.Value = 45;
        cold.Start();
        source.SetResult();
        Check(cold.Result == 10 && cont.Result == 10 && unwrap.Result == 10 && Slot.Value == 45, "task capture point");
        Slot.Value = 10;
        Console.WriteLine("Threads and task captures passed");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var a = Child(11, gate.Task);
        var b = Child(12, gate.Task);
        Check(Slot.Value == 10 && Other.Value == "parent", "builder scope");
        Slot.Value = 80;
        gate.SetResult();
        Check(a.Result == 11 && b.Result == 12 && Slot.Value == 80 && Other.Value == "parent", "isolated resumptions");
        Console.WriteLine("Async suspension passed");

        int safe = -1, direct = -1;
        using var cancel = new CancellationTokenSource();
        using var registration = cancel.Token.Register(() => { safe = Slot.Value; Slot.Value = 100; });
        using var immediate = cancel.Token.UnsafeRegister(_ => direct = Slot.Value, null);
        Slot.Value = 81;
        cancel.Cancel();
        Check(safe == 80 && direct == 81 && Slot.Value == 81, "registration context");
        int changes = 0;
        var observed = new AsyncLocal<int>(change => { if (change.ThreadContextChanged) ++changes; });
        var before = ExecutionContext.Capture()!;
        observed.Value = 42;
        ExecutionContext.Run(before, _ => Check(observed.Value == 0, "map changed"), null);
        Check(changes == 2 && observed.Value == 42, "notifications");
        Console.WriteLine("Registration and notifications passed");
    }
}
