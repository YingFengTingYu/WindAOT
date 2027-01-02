internal static partial class Program
{
    private sealed class LocalEvent : EventWaitHandle
    {
        internal LocalEvent(string? name, out bool created)
            : base(false, EventResetMode.ManualReset, name, default, out created) { }
    }

#pragma warning disable CA1416 // Verify the Unix contracts for the named overloads.
    private static void EventNames()
    {
        using var manual = new LocalEvent(null, out bool created);
        Check(created && !manual.WaitOne(0) && manual.Set() && manual.WaitOne(0) && manual.WaitOne(0),
            "derived manual event");
        using var automatic = new EventWaitHandle(true, EventResetMode.AutoReset, null, out bool fresh);
        Check(fresh && WaitHandle.WaitAll([automatic, manual], 0) && !automatic.WaitOne(0),
            "auto-reset and WaitAll");
        Check(WaitHandle.WaitAny([automatic, manual], 0) == 1 && manual.Reset() &&
            WaitHandle.WaitAny([automatic, manual], 0) == WaitHandle.WaitTimeout, "WaitAny and reset");

        foreach (bool sentinel in new[] { true, false })
        {
            created = sentinel;
            Unsupported(() => new LocalEvent("named", out created).Dispose(), "derived named event");
            Check(created == sentinel, "failed derived event creation modified out parameter");
            Unsupported(() => new EventWaitHandle(false, EventResetMode.AutoReset, "", out created).Dispose(),
                "empty event name");
            Check(created == sentinel, "failed empty-name creation modified out parameter");
        }
        try
        {
            using var invalid = new EventWaitHandle(true, (EventResetMode)17, "invalid");
            throw new InvalidOperationException("invalid reset mode accepted");
        }
        catch (ArgumentException e) { Check(e.ParamName == "mode", "reset mode validation order"); }

        int evaluated = 0;
        string NextName() { evaluated++; return "named"; }
        EventWaitHandle? result = manual;
        Unsupported(() => EventWaitHandle.OpenExisting(NextName()).Dispose(), "open named event");
        Unsupported(() => EventWaitHandle.OpenExisting("", default).Dispose(), "open with options");
        Unsupported(() => _ = EventWaitHandle.TryOpenExisting(null!, out result), "try open null name");
        Check(ReferenceEquals(result, manual), "failed TryOpenExisting changed result");
        Unsupported(() => _ = EventWaitHandle.TryOpenExisting(NextName(), default, out result), "try open with options");
        Check(ReferenceEquals(result, manual) && evaluated == 2, "named event argument evaluation");
        Console.WriteLine("PASS Unix event names WaitAny WaitAll");
    }
#pragma warning restore CA1416

    private static void Synchronization()
    {
        EventNames();
        using var entered = new SemaphoreSlim(0, 1);
        using var local = new ThreadLocal<int>(() => 17);
        var gate = new object();
        bool done = false;
        int observed = 0;
        local.Value = 23;
        var worker = new Thread(() =>
        {
            lock (gate)
            {
                observed = local.Value;
                local.Value = 42;
                entered.Release();
                while (!done && Monitor.Wait(gate, 10000)) { }
                if (done) observed += local.Value;
            }
        });
        worker.Start();
        Check(entered.Wait(10000) && !entered.Wait(0), "semaphore handoff");
        lock (gate)
        {
            done = true;
            Monitor.Pulse(gate);
        }
        Check(worker.Join(10000) && local.Value == 23 && observed == 59, "monitor and thread-local state");
        Console.WriteLine("PASS SemaphoreSlim Monitor ThreadLocal");
    }
}
