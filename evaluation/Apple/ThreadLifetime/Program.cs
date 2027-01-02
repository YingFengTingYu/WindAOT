static void Check(bool success, string operation)
{
    if (!success) throw new InvalidOperationException(operation);
}

static bool Waiting(Thread thread) => (thread.ThreadState & ThreadState.WaitSleepJoin) != 0;

#if NATIVE_EXIT
// Both callers enter Join after the managed worker has already stopped.
// Neither may return while the host could still be running a TLS destructor.
{
    int armed = 0, returned = 0;
    var target = new Thread(() => Volatile.Write(ref armed, Native.ArmNativeExit()));
    void Join()
    {
        target.Join();
        Interlocked.Increment(ref returned);
    }
    var a = new Thread(Join);
    var b = new Thread(Join);
    target.Start();
    try
    {
        Check(SpinWait.SpinUntil(() => Native.NativeExitPhase(0) == 1, 10000), "native exit");
        Check(Volatile.Read(ref armed) == 1 && !target.IsAlive, "managed exit");
        a.Start();
        b.Start();
        Check(SpinWait.SpinUntil(() => Volatile.Read(ref returned) != 0 || Waiting(a) && Waiting(b), 10000),
            "late joiners");
        Check(!SpinWait.SpinUntil(() => Volatile.Read(ref returned) != 0, 50)
            && Native.NativeExitPhase(0) == 1, "premature join");
        long start = Environment.TickCount64;
        Check(!target.Join(0) && !target.Join(20) && Environment.TickCount64 - start < 5000,
            "concurrent join ignored timeout");
    }
    finally { Native.NativeExitPhase(1); }
    Check(a.Join(10000) && b.Join(10000) && returned == 2 && Native.NativeExitPhase(0) == 3,
        "native exit handoff");
    Check(target.Join(0), "native exit repeated join");
    Console.WriteLine("PASS late joins after native thread-local teardown");
}
#endif

// Keep both joiners on the live signal, then exercise late callers on
// the same Thread. A timeout must not consume a successful join.
for (int round = 0; round < 12; ++round)
{
    using var gate = new ManualResetEvent(false);
    int value = 0;
    bool timed = false, untimed = false;
    var worker = new Thread(() => { if (gate.WaitOne(30000)) value = 17; });
    var first = new Thread(() => timed = worker.Join(15000) && value == 17);
    var second = new Thread(() => { worker.Join(); untimed = value == 17; });
    worker.Start();
    try
    {
        Check(!worker.Join(0) && !worker.Join(1), "timeout");
        first.Start();
        second.Start();
        Check(SpinWait.SpinUntil(() => Waiting(first) && Waiting(second), 10000), "joined workers");
        GC.Collect();
    }
    finally { gate.Set(); }
    Check(first.Join(15000) && second.Join(15000) && timed && untimed, "concurrent join");
    worker.Join();
    Check(worker.Join(0) && !worker.IsAlive, "repeated join");
    try { worker.Start(); throw new InvalidOperationException("restarted"); }
    catch (ThreadStateException) { }
    try { _ = worker.Priority; throw new InvalidOperationException("dead thread priority"); }
    catch (ThreadStateException) { }
}
Console.WriteLine("PASS concurrent timed and untimed joins, timeout, late join and rejected restart");

#if SIGNAL_STRESS
for (int batch = 0; batch < 3; ++batch)
#endif
{
    ExerciseRetained();
    for (int pass = 0; pass < 3; ++pass)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }
}

[System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
static void ExerciseRetained()
{
    // Limit the number of live OS threads even on a slow device. Keep references
    // so a late Join must still find the original native handle or completed state.
    int finished = 0;
    var retained = new List<Thread>();
    foreach (bool join in new[] { true, false })
    {
        for (int i = 0; i < 128; ++i)
        {
            var worker = new Thread(() => Interlocked.Increment(ref finished));
            worker.Start();
            if (join) Check(worker.Join(10000), "fast join");
            else Check(SpinWait.SpinUntil(() => !worker.IsAlive, 10000), "unjoined exit");
            retained.Add(worker);
        }
        Check(Volatile.Read(ref finished) == (join ? 128 : 256), "worker count");
        Console.WriteLine(join ? "PASS 128 short joined threads" : "PASS 128 short unjoined threads");
    }
    GC.Collect();
    GC.WaitForPendingFinalizers();
    for (int i = 0; i < retained.Count; ++i)
    {
        Check(!retained[i].IsAlive, "stopped");
        if (i % 2 == 0) Check(retained[i].Join(10000) && retained[i].Join(0), "post-collection join");
    }
    // Release the individual references explicitly. A conservative root to
    // the list itself must not pin an entire batch during the next GC.
    retained.Clear();
    Console.WriteLine("PASS retained thread objects after collection");
}

#if NATIVE_EXIT
static class Native
{
    [System.Runtime.InteropServices.DllImport("__Internal")]
    public static extern int ArmNativeExit();
    [System.Runtime.InteropServices.DllImport("__Internal")]
    public static extern int NativeExitPhase(int open);
}
#endif
