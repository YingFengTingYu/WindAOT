namespace WindAOT.Managed;

internal sealed class LoopOptions
{
    private int degree = -1;
    public int MaxDegreeOfParallelism
    {
        get => degree;
        set
        {
            if (value == 0 || value < -1) throw new ArgumentOutOfRangeException(nameof(value));
            degree = value;
        }
    }
    public CancellationToken CancellationToken { get; set; }
    public TaskScheduler? TaskScheduler { get; set; } = TaskScheduler.Default;
}

internal readonly struct LoopResult(bool completed)
{
    public bool IsCompleted => completed;
    public long? LowestBreakIteration => null;
}

internal static class ParallelLoops
{
    public static LoopResult ForEach<T>(IEnumerable<T> source, Action<T> body) => ForEach(source, new LoopOptions(), body);

    public static LoopResult ForEach<T>(IEnumerable<T> source, LoopOptions parallelOptions, Action<T> body)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(parallelOptions);
        ArgumentNullException.ThrowIfNull(body);
        var token = parallelOptions.CancellationToken;
        token.ThrowIfCancellationRequested();
        if (parallelOptions.TaskScheduler is { } scheduler && scheduler != TaskScheduler.Default)
            throw new NotSupportedException("Parallel.ForEach requires the default task scheduler.");
        int degree = parallelOptions.MaxDegreeOfParallelism;
        if (degree == -1) degree = Environment.ProcessorCount;
        using var cursor = source.GetEnumerator();
        new Loop<T>(cursor, body, token, degree).Run();
        return new(true);
    }

    private sealed class Loop<T>(IEnumerator<T> cursor, Action<T> body, CancellationToken token, int degree)
    {
        private int workers = 1;
        private bool done;
        private List<Exception>? failures;

        internal void Run()
        {
            Worker();
            lock (this)
                while (workers != 0) Monitor.Wait(this);
            // Only cancellation of this loop's own token can replace the
            // aggregate. Preserve unrelated cancellation and mixed failures.
            if (failures != null)
                foreach (var error in failures)
                    if (!token.IsCancellationRequested || error is not OperationCanceledException canceled ||
                        canceled.CancellationToken != token)
                        throw new AggregateException(failures);
            token.ThrowIfCancellationRequested();
        }

        private void Fail(Exception error)
        {
            done = true;
            (failures ??= new()).Add(error);
        }

        private bool TryTake(bool first, out T item)
        {
            lock (this)
            {
                item = default!;
                if (done || token.IsCancellationRequested) return false;
                try
                {
                    if (!cursor.MoveNext()) { done = true; return false; }
                    item = cursor.Current;
                    if (token.IsCancellationRequested) return false;
                    // Grow on demand, one successor per worker. The caller
                    // participates and no one queues an action per element.
                    if (first && workers < degree)
                    {
                        Work.Queue(Worker);
                        ++workers;
                    }
                    return true;
                }
                catch (Exception error)
                {
                    // Stop other workers before releasing a faulted cursor.
                    Fail(error);
                    return false;
                }
            }
        }

        private void Worker()
        {
            try
            {
                bool first = true;
                while (TryTake(first, out var item))
                {
                    first = false;
                    body(item);
                }
            }
            catch (Exception error)
            {
                lock (this) Fail(error);
            }
            finally
            {
                lock (this)
                    if (--workers == 0) Monitor.PulseAll(this);
            }
        }
    }
}
