using System.Collections;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;

internal static class Program
{
    private static void Check(bool passed, [CallerLineNumber] int line = 0)
    {
        if (!passed) throw new InvalidOperationException($"Concurrent check failed at line {line}.");
    }

    private static void Queue()
    {
        var queue = new ConcurrentQueue<int>(new[] { 2, 3, 4 });
        Check(queue.TryPeek(out int first) && first == 2 && queue.Count == 3);
        using var snapshot = queue.GetEnumerator();
        Check(queue.TryDequeue(out first) && first == 2);
        queue.Enqueue(5);
        int[] copy = new int[4];
        queue.CopyTo(copy, 1);
        Check(copy[0] == 0 && copy[1] == 3 && copy[2] == 4 && copy[3] == 5);
        ((ICollection)queue).CopyTo(copy, 0);
        Check(copy[0] == 3 && copy[1] == 4 && copy[2] == 5);
        var boxed = new object[3];
        ((ICollection)queue).CopyTo(boxed, 0);
        Check((int)boxed[0] == 3 && (int)boxed[2] == 5);
        Check(copy.GetType().GetElementType() == typeof(int));
        Check(typeof(string[][]).GetElementType()!.GetElementType() == typeof(string));
        Check(typeof(string).GetElementType() == null);
        queue.Clear();
        Check(queue.IsEmpty && !queue.TryDequeue(out first) && first == 0);
        for (int i = 2; i <= 4; ++i) Check(snapshot.MoveNext() && snapshot.Current == i);
        Check(!snapshot.MoveNext());
        IProducerConsumerCollection<int> collection = queue;
        Check(collection.TryAdd(6) && collection.TryTake(out int value) && value == 6);

        var failures = new ConcurrentQueue<Exception>();
        var cause = new FormatException("cause");
        failures.Enqueue(new InvalidOperationException("first", cause));
        failures.Enqueue(new ArgumentException("second"));
        var aggregate = new AggregateException(failures);
        failures.Clear();
        GC.Collect();
        Check(aggregate.InnerExceptions.Count == 2 && aggregate.InnerExceptions[1].Message == "second");
        Check(aggregate.InnerException == aggregate.InnerExceptions[0] && aggregate.InnerException?.InnerException == cause);
    }

    private static void Options()
    {
        Check(Environment.ProcessorCount > 0);
        var options = new ParallelOptions();
        Check(options.MaxDegreeOfParallelism == -1 && options.TaskScheduler == TaskScheduler.Default);
        Check(!options.CancellationToken.CanBeCanceled && !default(ParallelLoopResult).IsCompleted);
        foreach (int invalid in new[] { 0, -2 })
        {
            try { options.MaxDegreeOfParallelism = invalid; Check(false); }
            catch (ArgumentOutOfRangeException) { }
        }
        options.MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount);
        options.TaskScheduler = null;
        Check(Parallel.ForEach(Array.Empty<int>(), options, static _ => Check(false)).IsCompleted);
        try { Parallel.ForEach((IEnumerable<int>)null!, options, static _ => { }); Check(false); }
        catch (ArgumentNullException) { }
        try { Parallel.ForEach(new int[1], null!, static _ => { }); Check(false); }
        catch (ArgumentNullException) { }
        try { Parallel.ForEach(new int[1], options, (Action<int>)null!); Check(false); }
        catch (ArgumentNullException) { }
    }

    private sealed class Payload(int index)
    {
        internal readonly int Index = index;
        internal readonly string Text = index.ToString();
    }

    private static IEnumerable<Payload> Items(Action disposed)
    {
        try
        {
            for (int i = 0; i < 32; ++i) yield return new Payload(i);
        }
        finally { disposed(); }
    }

    private static void Overlap()
    {
        var results = new ConcurrentQueue<Payload>();
        int started = 0, active = 0, disposed = 0;
        using var both = new ManualResetEvent(false);
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2 };
        ParallelLoopResult result = Parallel.ForEach(Items(() => ++disposed), options, item =>
        {
            int running = Interlocked.Increment(ref active);
            try
            {
                Check(running <= 2);
                int number = Interlocked.Increment(ref started);
                // A sequential fallback cannot satisfy this rendezvous. The
                // second worker collects while the first holds a live item.
                if (number == 2) { GC.Collect(); both.Set(); }
                if (number == 1) Check(both.WaitOne(10000));
                if (number <= 4) Thread.Sleep(2);
                Check(item.Text == item.Index.ToString());
                results.Enqueue(item);
            }
            finally { Interlocked.Decrement(ref active); }
        });
        Check(result.IsCompleted && !result.LowestBreakIteration.HasValue);
        Check(disposed == 1 && started == 32 && active == 0 && results.Count == 32);
        GC.Collect();
        int[] seen = new int[32];
        Parallel.ForEach(results, options, _ =>
        {
            Check(results.TryDequeue(out var item));
            Interlocked.Increment(ref seen[item!.Index]);
        });
        Check(results.IsEmpty);
        foreach (int count in seen) Check(count == 1);
    }

    private static IEnumerable<int> Broken(Action disposed)
    {
        try { yield return 1; throw new FormatException("iterator"); }
        finally { disposed(); }
    }

    private static void Failures()
    {
        using var both = new ManualResetEvent(false);
        var errors = new Exception[] { new FormatException("first"), new InvalidOperationException("second") };
        int started = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2 };
        try
        {
            Parallel.ForEach(new int[32], options, _ =>
            {
                int index = Interlocked.Increment(ref started) - 1;
                if (index == 1) both.Set();
                Check(both.WaitOne(10000));
                if (index == 0) Thread.Sleep(2);
                throw errors[index];
            });
            Check(false);
        }
        catch (AggregateException failure)
        {
            var all = failure.InnerExceptions;
            Check(started == 2 && all.Count == 2 && all[0] != all[1]);
            Check((all[0] == errors[0] && all[1] == errors[1]) || (all[0] == errors[1] && all[1] == errors[0]));
        }

        int disposed = 0;
        options.MaxDegreeOfParallelism = 1;
        try { Parallel.ForEach(Broken(() => ++disposed), options, static _ => { }); Check(false); }
        catch (AggregateException failure) { Check(disposed == 1 && failure.InnerException is FormatException); }
    }

    private static void Cancellation()
    {
        using var cancel = new CancellationTokenSource();
        var options = new ParallelOptions { MaxDegreeOfParallelism = 1, CancellationToken = cancel.Token };
        int started = 0;
        try
        {
            Parallel.ForEach(new int[4], options, _ =>
            {
                ++started;
                cancel.Cancel();
                cancel.Token.ThrowIfCancellationRequested();
            });
            Check(false);
        }
        catch (OperationCanceledException ex) { Check(started == 1 && ex.CancellationToken == cancel.Token); }
        try { Parallel.ForEach(Array.Empty<int>(), options, static _ => { }); Check(false); }
        catch (OperationCanceledException ex) { Check(ex.CancellationToken == cancel.Token); }

        using var other = new CancellationTokenSource();
        options.CancellationToken = other.Token;
        try
        {
            Parallel.ForEach(new int[1], options, _ =>
            {
                other.Cancel();
                cancel.Token.ThrowIfCancellationRequested();
            });
            Check(false);
        }
        catch (AggregateException ex)
        {
            Check(ex.InnerException is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token);
        }
    }

    // Selected only by the verifier's negative --entry probe.
    private static void UnsupportedLoopState() =>
        Parallel.ForEach(new int[1], new ParallelOptions(), static (_, _) => { });

    private static void Main()
    {
        Queue();
        Options();
        Overlap();
        Failures();
        Cancellation();
        int sum = 0;
        Check(Parallel.ForEach(new[] { 1, 2, 3 }, i => Interlocked.Add(ref sum, i)).IsCompleted && sum == 6);
        Console.WriteLine("Concurrent queue and parallel loop passed");
    }
}
