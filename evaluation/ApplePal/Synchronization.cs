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
        var entered = new SemaphoreSlim(0, 1);
        var local = new ThreadLocal<int>(() => 17);
        var gate = new object();
        bool done = false;
        int observed = 0;
        // Carry across bit 32, then compare values differing only in the high word.
        const long initial = 0x12345678_FFFFFFFEL;
        const long added = 0x12345679_00000001L;
        const long reply = unchecked((long)0xFEDCBA98_76543210UL);
        long shared = 0;
        Exception? failure = null;
        local.Value = 23;
        var worker = new Thread(() =>
        {
            try
            {
                lock (gate)
                {
                    observed = local.Value;
                    local.Value = 42;
                    Volatile.Write(ref shared, initial);
                    entered.Release();
                    while (!done && Monitor.Wait(gate, 10000)) { }
                    if (done)
                    {
                        observed += local.Value;
                        Check(Volatile.Read(ref shared) == added, "64-bit volatile read");
                        Check(Interlocked.CompareExchange(ref shared, reply, added ^ (1L << 32)) == added &&
                            Interlocked.CompareExchange(ref shared, reply, added) == added, "64-bit compare exchange");
                    }
                }
            }
            catch (Exception error) { failure = error; }
        });
        worker.Start();
        bool signaled = entered.Wait(10000) && !entered.Wait(0);
        long sum;
        lock (gate)
        {
            sum = Interlocked.Add(ref shared, 3);
            done = true;
            Monitor.Pulse(gate);
        }
        // Avoid disposing state still in use by a timed-out worker. Report a
        // worker exception from the test thread so the other groups can run.
        Check(worker.Join(10000), "worker join");
        using (entered)
        using (local)
        {
            if (failure != null) throw failure;
            Check(signaled, "semaphore handoff");
            Check(local.Value == 23 && observed == 59, "monitor and thread-local state");
            Check(sum == added && Interlocked.Read(ref shared) == reply, "64-bit add and read");
        }
        Console.WriteLine("PASS SemaphoreSlim Monitor ThreadLocal");
    }
}
