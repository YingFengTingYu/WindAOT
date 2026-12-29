using System.Diagnostics;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private sealed class Pump : SynchronizationContext
    {
        private readonly Queue<(SendOrPostCallback Call, object? State)> _queue = new();

        public override void Post(SendOrPostCallback call, object? state)
        {
            lock (_queue) _queue.Enqueue((call, state));
        }

        public void RunOne()
        {
            (SendOrPostCallback Call, object? State) item;
            lock (_queue)
            {
                if (_queue.Count == 0) return;
                item = _queue.Dequeue();
            }
            item.Call(item.State);
        }
    }

    private static int detached, resumed, canceled, raced, errors;

    private static async Task Detached()
    {
        await Task.Delay(20).ConfigureAwait(false);
        Interlocked.Increment(ref detached);
    }

    private static async Task OnContext(Pump context)
    {
        int caller = Environment.CurrentManagedThreadId;
        await Task.Delay(30);
        if (Environment.CurrentManagedThreadId != caller || SynchronizationContext.Current != context)
            Interlocked.Increment(ref errors);
        var pending = new TaskCompletionSource<int>();
        try
        {
            await pending.Task.WaitAsync(TimeSpan.FromMilliseconds(20));
            Interlocked.Increment(ref errors);
        }
        catch (TimeoutException)
        {
            if (Environment.CurrentManagedThreadId == caller && SynchronizationContext.Current == context)
                Interlocked.Increment(ref resumed);
        }
    }

    private static async Task Cancelable(CancellationToken token, bool race)
    {
        try
        {
            await Task.Delay(race ? 20 : 30000, token);
            if (!race) Interlocked.Increment(ref errors);
        }
        catch (OperationCanceledException ex)
        {
            if (ex.CancellationToken != token) Interlocked.Increment(ref errors);
        }
        if (race) Interlocked.Increment(ref raced);
        else Interlocked.Increment(ref canceled);
    }

    private static int Main()
    {
        _ = Detached();
        var owner = new Thread(() => { _ = Detached(); });
        owner.Start();
        owner.Join();

        var context = new Pump();
        SynchronizationContext.SetSynchronizationContext(context);
        using var source = new CancellationTokenSource();
        _ = OnContext(context);
        _ = Cancelable(source.Token, false);
        for (int i = 0; i < 16; i++) _ = Cancelable(source.Token, true);
        var cancel = new Thread(() => { Thread.Sleep(20); source.Cancel(); });
        cancel.Start();

        // Only process callbacks posted to the context. Task waits can pump the scheduler.
        var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 3000)
        {
            context.RunOne();
            if (Volatile.Read(ref detached) == 2 && resumed == 1 && canceled == 1 && raced == 16) break;
            Thread.Sleep(1);
        }
        cancel.Join();
        SynchronizationContext.SetSynchronizationContext(null);
        Console.WriteLine($"detached={detached} resumed={resumed} canceled={canceled} raced={raced} errors={errors}");
        _ = Task.Delay(30000); // Shutdown must not wait for an outstanding timer.
        return detached == 2 && resumed == 1 && canceled == 1 && raced == 16 && errors == 0 ? 0 : 1;
    }
}
