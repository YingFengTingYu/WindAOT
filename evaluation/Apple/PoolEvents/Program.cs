// Run with DOTNET_PROCESSOR_COUNT=1. A long-lived consumer holds the only
// base worker. A replacement must be able to drain more than one callback.
if (Environment.ProcessorCount != 1)
    throw new InvalidOperationException("Run with DOTNET_PROCESSOR_COUNT=1");

foreach (bool timed in new[] { false, true })
{
    using var entered = new ManualResetEvent(false);
    using var release = new ManualResetEvent(false);
    using var returned = new ManualResetEvent(false);
    using var drained = new ManualResetEvent(false);
    int processed = 0;
    bool signaled = false;
    Thread? consumer = null;
    ThreadPool.QueueUserWorkItem(_ =>
    {
        consumer = Thread.CurrentThread;
        // Exercise both arrival orders: a queued item when the worker
        // blocks, and a new item after all base workers have parked.
        if (!timed) ThreadPool.QueueUserWorkItem(Next);
        entered.Set();
        signaled = timed ? release.WaitOne(30000) : release.WaitOne();
        returned.Set();
    });
    void Next(object? _)
    {
        if (Interlocked.Increment(ref processed) == 48) drained.Set();
        else ThreadPool.QueueUserWorkItem(Next);
    }
    bool progressed;
    try
    {
        if (!entered.WaitOne(10000)) throw new TimeoutException("consumer");
        if (timed)
        {
            if (!SpinWait.SpinUntil(() => (consumer!.ThreadState & ThreadState.WaitSleepJoin) != 0, 10000))
                throw new TimeoutException("consumer did not park");
            ThreadPool.QueueUserWorkItem(Next);
        }
        progressed = drained.WaitOne(10000);
    }
    finally
    {
        release.Set();
        if (!returned.WaitOne(10000)) throw new TimeoutException("consumer release");
    }
    if (!drained.WaitOne(10000) || !progressed || processed != 48 || !signaled)
        throw new InvalidOperationException("queue stalled behind WaitOne");
    Console.WriteLine($"PASS WaitOne timed={timed}, callbacks={processed}");
}

using var probe = new AutoResetEvent(true);
using var complete = new ManualResetEvent(false);
bool observed = false;
ThreadPool.QueueUserWorkItem(_ =>
{
    observed = probe.WaitOne(0) && !probe.WaitOne(0) && !probe.WaitOne(20) &&
        (Thread.CurrentThread.ThreadState & ThreadState.WaitSleepJoin) == 0 &&
        probe.Set() && probe.WaitOne(1000) && !probe.WaitOne(0);
    complete.Set();
});
if (!complete.WaitOne(10000) || !observed)
    throw new InvalidOperationException("event poll, timeout or wait state");
Console.WriteLine("PASS event poll timeout reset and worker state");
