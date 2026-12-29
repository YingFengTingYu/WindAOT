using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Check(bool ok, [CallerLineNumber] int line = 0)
    {
        if (!ok) throw new InvalidOperationException("Wait check failed at " + line);
    }

    private static void Argument(Action action, string name, bool range)
    {
        try { action(); }
        catch (ArgumentException ex)
        {
            Check(ex.ParamName == name && range == (ex is ArgumentOutOfRangeException));
            return;
        }
        throw new InvalidOperationException("Expected argument exception");
    }

    private static void Canceled(Action action, CancellationToken token)
    {
        try { action(); }
        catch (OperationCanceledException ex) { Check(ex.CancellationToken == token); return; }
        throw new InvalidOperationException("Expected cancellation");
    }

    private static void Validate()
    {
        Thread.Sleep(0);
        Thread.Sleep(TimeSpan.Zero);
        Argument(() => Thread.Sleep(-2), "millisecondsTimeout", true);
        Task done = Task.CompletedTask;
        Task[] invalid = [done, null!];
        var canceled = new CancellationToken(true);
        Argument(() => Task.WaitAny(null!, -2, canceled), "tasks", false);
        Argument(() => Task.WaitAny(invalid, -2, canceled), "millisecondsTimeout", true);
        Argument(() => Task.WaitAny(invalid, 0), "tasks", false);
        Argument(() => Task.WaitAny(null!, TimeSpan.FromMilliseconds(-2)), "timeout", true);
        Argument(() => Task.WaitAny([done], TimeSpan.MaxValue), "timeout", true);
        Canceled(() => Task.WaitAny(invalid, 0, canceled), canceled);
        Canceled(() => Task.WaitAny([done], canceled), canceled);
        Check(Task.WaitAny([], 0) == -1 && Task.WaitAny([], CancellationToken.None) == -1);
        Check(Task.WaitAny([done], TimeSpan.FromTicks(-19999)) == 0);
        var pending = new TaskCompletionSource<int>();
        Check(Task.WaitAny([pending.Task], TimeSpan.FromTicks(-9999)) == -1);
        Check(Task.WaitAny([pending.Task], 0) == -1 && Task.WaitAny([pending.Task], 3) == -1);
        var fault = Task.FromException<int>(new FormatException());
        Task stopped = Task.FromCanceled<int>(canceled);
        Check(Task.WaitAny([pending.Task, fault, stopped], 100) == 1 && fault.IsFaulted);
        Check(Task.WaitAny([stopped, fault], 0) == 0 && stopped.IsCanceled);
        Check(Task.WaitAny([done, done], Timeout.InfiniteTimeSpan) == 0);
        Check(Task.WaitAny([pending.Task, done]) == 1);
        // An elapsed delay must not lose its earlier position to a completed
        // singleton just because this thread has not pumped its timers yet.
        var previous = Task.Delay(2);
        Thread.Sleep(80);
        Check(Task.WaitAny([previous, done], 0) == 0);
        Console.WriteLine("arguments, cancellation order and completed inputs");
    }

    private static void WaitAllTimeouts()
    {
        Task done = Task.CompletedTask;
        var pending = new TaskCompletionSource<int>();
        Argument(() => Task.WaitAll(null!, TimeSpan.FromMilliseconds(-2)), "timeout", true);
        Argument(() => Task.WaitAll(null!, TimeSpan.Zero), "tasks", false);
        Argument(() => Task.WaitAll([pending.Task, null!], TimeSpan.Zero), "tasks", false);
        Argument(() => Task.WaitAll([done], TimeSpan.FromTicks((int.MaxValue + 1L) * 10000)), "timeout", true);
        Check(Task.WaitAll([], TimeSpan.Zero));
        Check(Task.WaitAll([done], TimeSpan.FromTicks(int.MaxValue * 10000L + 9999)));
        Check(Task.WaitAll([done, done], TimeSpan.FromTicks(-19999)));
        Check(!Task.WaitAll([pending.Task], TimeSpan.FromTicks(-9999)));

        var error = new FormatException("wait-all");
        var fault = Task.FromException(error);
        var token = new CancellationToken(true);
        var stopped = Task.FromCanceled(token);
        Task[] mixed = [fault, pending.Task, stopped, fault];
        Check(!Task.WaitAll(mixed, TimeSpan.Zero));
        for (int i = 0; i < 4; ++i)
            Check(!Task.WaitAll(mixed, TimeSpan.FromMilliseconds(2)));
        pending.SetResult(3);
        try
        {
            Task.WaitAll(mixed, TimeSpan.Zero);
            throw new InvalidOperationException("Expected all failures");
        }
        catch (AggregateException ex)
        {
            Check(ex.InnerExceptions.Count == 3 && ReferenceEquals(ex.InnerExceptions[0], error)
                && ex.InnerExceptions[1] is TaskCanceledException canceled && canceled.CancellationToken == token
                && ReferenceEquals(ex.InnerExceptions[2], error));
        }

        var late = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task[] tasks = [done, late.Task, late.Task, Task.Delay(10)];
        Check(!Task.WaitAll(tasks, TimeSpan.FromMilliseconds(2)));
        var worker = new Thread(() => late.SetResult(7));
        worker.Start();
        Check(Task.WaitAll(tasks, TimeSpan.FromSeconds(5)));
        worker.Join();
        Check(late.Task.Result == 7 && Task.WaitAll(tasks, TimeSpan.Zero));
        Check(Task.WaitAll([Task.Delay(5)], Timeout.InfiniteTimeSpan));
    }

    private static void Waits()
    {
        var pending = new TaskCompletionSource<int>();
        Task[] poll = [pending.Task, pending.Task];
        for (int i = 0; i < 32; i++)
        {
            Check(Task.WaitAny(poll, 1) == -1);
            if ((i & 7) == 0) GC.Collect();
        }
        using var cancel = new CancellationTokenSource();
        using var gate = new ManualResetEventSlim(false);
        var winner = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var setter = new Thread(() =>
        {
            gate.Wait();
            GC.Collect();
            winner.SetException(new FormatException("faulted winner"));
        });
        setter.Start();
        gate.Set();
        Check(Task.WaitAny([pending.Task, winner.Task, winner.Task], 5000, cancel.Token) == 1);
        Check(setter.Join(5000) && winner.Task.IsFaulted);
        Check(Task.WaitAny([pending.Task, Task.Delay(15)], TimeSpan.FromSeconds(5)) == 1);
        Task? remote = null;
        var owner = new Thread(() => remote = Task.Delay(10));
        owner.Start();
        Check(owner.Join(5000));
        Check(Task.WaitAny([pending.Task, remote!], 3000) == 1);

        cancel.CancelAfter(10);
        Canceled(() => Task.WaitAny(poll, 3000, cancel.Token), cancel.Token);
        using var stop = new CancellationTokenSource();
        var canceler = new Thread(() => { Thread.Sleep(10); stop.Cancel(); });
        canceler.Start();
        Canceled(() => Task.WaitAny(poll, stop.Token), stop.Token);
        Check(canceler.Join(5000));
        pending.SetResult(7);
        Check(Task.WaitAny(poll, 0) == 0);
        Console.WriteLine("timeouts, duplicate inputs, remote timers and wakeups");
    }

    private readonly struct Job(int id, string text)
    {
        internal readonly int Id = id;
        internal readonly string Text = text;
    }

    private static void Queue()
    {
        using var source = new CancellationTokenSource();
        var token = source.Token;
        using var jobs = new BlockingCollection<Job>(1);
        Job job = new(9, "old");
        Check(!jobs.TryTake(out job, TimeSpan.FromTicks(9999)) && job.Id == 0 && job.Text == null);
        Check(!jobs.TryTake(out job, 2, token));
        jobs.Add(new(5, "first"));
        var producer = new Thread(() => { jobs.Add(new(7, "second")); jobs.CompleteAdding(); });
        producer.Start();
        GC.Collect();
        Check(jobs.TryTake(out job, -1, token) && job.Id == 5 && job.Text == "first");
        Check(jobs.TryTake(out job, TimeSpan.FromSeconds(5)) && job.Id == 7 && job.Text == "second");
        Check(producer.Join(5000) && jobs.IsCompleted);
        Check(!jobs.TryTake(out job, -1, token) && job.Text == null);
        source.Cancel();
        job = new(9, "old");
        Canceled(() => jobs.TryTake(out job, 0, token), token);
        Check(job.Text == null && job.Id == 0);

        using var queue = new BlockingCollection<int>();
        int item = 31;
        queue.Add(12);
        Canceled(() => queue.TryTake(out item, 0, token), token);
        Check(item == 0 && queue.Count == 1);
        Check(queue.TryTake(out item, TimeSpan.FromTicks(-19999)) && item == 12);
        try { queue.TryTake(out item, TimeSpan.FromMilliseconds(-2)); Check(false); }
        catch (ArgumentOutOfRangeException ex)
        {
            Check(ex.ParamName == "timeout" && ex.ActualValue is TimeSpan t && t.Ticks == -20000);
        }
        queue.Dispose();
        Argument(() => queue.TryTake(out item, -2, token), "millisecondsTimeout", true);
        try { queue.TryTake(out item, 0, token); Check(false); }
        catch (ObjectDisposedException) { Check(item == 12); }
        Console.WriteLine("job FIFO, bounded producer, completion and out values");
    }

    private static void Consumers()
    {
        using var data = new BlockingCollection<string>();
        using var stop = new CancellationTokenSource();
        string? first = "stale", second = null;
        bool observed = false;
        var a = new Thread(() =>
        {
            try { data.TryTake(out first, -1, stop.Token); }
            catch (OperationCanceledException ex) { observed = ex.CancellationToken == stop.Token; }
        });
        var b = new Thread(() => data.TryTake(out second, -1, CancellationToken.None));
        a.Start();
        b.Start();
        Thread.Sleep(10);
        GC.Collect();
        stop.Cancel();
        data.Add("kept");
        data.CompleteAdding();
        Check(a.Join(5000) && b.Join(5000));
        Check(observed && first == null && second == "kept" && data.IsCompleted);
        Console.WriteLine("independent consumers, cancellation and GC");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference WinAgainst(Task pending)
    {
        var timer = Task.Delay(3);
        var weak = new WeakReference(timer);
        Check(Task.WaitAny([pending, timer], 5000) == 1);
        return weak;
    }

    private static void Races()
    {
        var never = new TaskCompletionSource<int>();
        var many = new Task[96];
        for (int i = 0; i < many.Length - 1; ++i) many[i] = never.Task;
        many[^1] = Task.Delay(10);
        Check(Task.WaitAny(many, 5000) == many.Length - 1);
        using (var stop = new CancellationTokenSource())
        using (var lifetime = new CancellationTokenSource())
        {
            Task far = Task.Delay(30000, lifetime.Token);
            stop.CancelAfter(15);
            Canceled(() => Task.WaitAny([far], Timeout.Infinite, stop.Token), stop.Token);
            Check(!far.IsCompleted);
            lifetime.Cancel();
        }
        var references = new WeakReference[16];
        for (int i = 0; i < references.Length; ++i) references[i] = WinAgainst(never.Task);
        GC.Collect();
        GC.Collect();
        int released = 0;
        foreach (var reference in references) if (!reference.IsAlive) released++;
        Check(released >= references.Length / 2);

        for (int i = 0; i < 16; ++i)
        {
            var value = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var stop = new CancellationTokenSource();
            using var gate = new ManualResetEventSlim(false);
            var cancel = new Thread(() => { gate.Wait(); stop.Cancel(); });
            var finish = new Thread(() => { gate.Wait(); value.TrySetResult(17); });
            cancel.Start();
            finish.Start();
            gate.Set();
            try { Check(Task.WaitAny([never.Task, value.Task], 5000, stop.Token) == 1); }
            catch (OperationCanceledException ex) { Check(ex.CancellationToken == stop.Token); }
            Check(finish.Join(5000) && cancel.Join(5000) && value.Task.Result == 17);
            if ((i & 3) == 0) GC.Collect();
        }
        never.SetResult(9);
        Check(Task.WaitAny(many, 0) == 0);
        using var bytes = new BlockingCollection<byte>();
        byte[] slots = [30, 31, 32];
        var canceled = new CancellationToken(true);
        Canceled(() => bytes.TryTake(out slots[1], -1, canceled), canceled);
        Check(slots[0] == 30 && slots[1] == 0 && slots[2] == 32);
        Console.WriteLine("large joins, losing registrations, cancellation races and packed out");
    }

    private static void AddOrCancel()
    {
        for (int i = 0; i < 16; i++)
        {
            using var jobs = new BlockingCollection<int>();
            using var stop = new CancellationTokenSource();
            using var gate = new ManualResetEventSlim(false);
            var producer = new Thread(() => { gate.Wait(); jobs.Add(47); jobs.CompleteAdding(); });
            var canceler = new Thread(() => { gate.Wait(); stop.Cancel(); });
            int next = -1;
            bool got = false;
            producer.Start();
            canceler.Start();
            gate.Set();
            try { got = jobs.TryTake(out next, 5000, stop.Token); }
            catch (OperationCanceledException ex) { Check(ex.CancellationToken == stop.Token); }
            Check(producer.Join(5000) && canceler.Join(5000));
            if (got) Check(next == 47);
            else Check(next == 0 && jobs.TryTake(out next) && next == 47);
            Check(jobs.IsCompleted);
        }
        Console.WriteLine("cancel and enqueue conserve every item");
    }

    private static void Main(string[] args)
    {
        if (args is ["--yield-sample"])
        {
            // Scheduling determines the true count. Keep this diagnostic
            // out of the byte-for-byte comparison of regular output.
            int switched = 0;
            for (int i = 0; i < 32768; ++i)
                if (Thread.Yield()) ++switched;
            Console.WriteLine(switched);
            return;
        }
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Validate();
        WaitAllTimeouts();
        Waits();
        Queue();
        Consumers();
        Races();
        AddOrCancel();
#if WAIT_ZSTD
        WorkerShutdown();
#endif
    }

#if WAIT_ZSTD
    private static unsafe void WorkerShutdown()
    {
        for (int i = 0; i < 4; i++)
        {
            void* pool = ZstdSharp.Unsafe.Methods.ZSTD_createThreadPool(2);
            Check(pool != null);
            try
            {
                Thread.Sleep(20);
                GC.Collect();
            }
            finally { ZstdSharp.Unsafe.Methods.ZSTD_freeThreadPool(pool); }
        }
        Console.WriteLine("ZstdSharp workers joined after collection");
    }
#endif
}
