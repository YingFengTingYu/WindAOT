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
    public StopKey CancellationToken { get; set; }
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
        int degree = parallelOptions.MaxDegreeOfParallelism;
        if (degree == -1) degree = Environment.ProcessorCount;
        using var cursor = source.GetEnumerator();
        new Loop<T>(cursor, body, token, degree).Run();
        return new(true);
    }

    private sealed class Loop<T>(IEnumerator<T> cursor, Action<T> body, StopKey token, int degree)
    {
        private int workers = 1;
        private bool done;
        private List<Exception>? failures;

        internal void Run()
        {
            Worker();
            lock (this)
                while (workers != 0) Monitor.Wait(this);
            if (failures != null) throw new AggregateException(failures);
            token.ThrowIfCancellationRequested();
        }

        private void Worker()
        {
            try
            {
                bool first = true;
                while (true)
                {
                    T item;
                    lock (this)
                    {
                        if (done || token.IsCancellationRequested) return;
                        if (!cursor.MoveNext()) { done = true; return; }
                        item = cursor.Current;
                        // Grow on demand, one successor per worker. The caller
                        // participates and no one queues an action per element.
                        if (first && workers < degree)
                        {
                            Work.Queue(Worker);
                            ++workers;
                        }
                        first = false;
                    }
                    body(item);
                }
            }
            catch (Exception error)
            {
                lock (this)
                {
                    done = true;
                    (failures ??= new()).Add(error);
                }
            }
            finally
            {
                lock (this)
                    if (--workers == 0) Monitor.PulseAll(this);
            }
        }
    }
}
