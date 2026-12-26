namespace WindAOT.Managed;

internal sealed class ConcurrentMap<K,V> where K : notnull
{
    private readonly Dictionary<K,V> values = new();
    public V GetOrAdd(K key, Func<K,V> factory)
    {
        lock (values) if (values.TryGetValue(key, out var hit)) return hit;
        V value = factory(key);
        lock (values)
        {
            if (values.TryGetValue(key, out var hit)) return hit;
            values.Add(key, value);
            return value;
        }
    }
    public V this[K key]
    {
        get { lock (values) return values[key]; }
        set { lock (values) values[key] = value; }
    }
    public bool TryRemove(K key, out V value) { lock (values) return values.Remove(key, out value!); }
    public void Clear() { lock (values) values.Clear(); }
}

internal sealed class Deferred<T>(Func<T> factory)
{
    private T value = default!;
    private Exception? failure;
    private bool ready, computing;
    public T Value
    {
        get
        {
            lock (this)
            {
                if (failure != null) throw failure;
                if (computing) throw new InvalidOperationException();
                if (!ready)
                {
                    computing = true;
                    try { value = factory(); ready = true; }
                    catch (Exception ex) { failure = ex; throw; }
                    finally { computing = false; }
                }
                return value;
            }
        }
    }
}

internal static class Pipes
{
    public static Pipe<T> CreateBounded<T>(int capacity) => new(capacity);
}
internal class Pipe<TIn,TOut>
{
    public PipeReader<TOut> Reader { get; protected set; } = null!;
    public PipeWriter<TIn> Writer { get; protected set; } = null!;
}
internal sealed class Pipe<T> : Pipe<T,T>
{
    internal readonly Queue<T> Queue = new();
    internal readonly int Capacity;
    internal bool Complete;
    internal Exception? Failure;
    internal List<Promise<bool>>? Waiting;
    public Pipe(int capacity)
    {
        if (capacity <= 0) throw new ArgumentOutOfRangeException(nameof(capacity));
        Capacity = capacity;
        Reader = new(this);
        Writer = new(this);
    }
    internal void Notify()
    {
        var tasks = Waiting;
        Waiting = null;
        if (tasks != null)
            foreach (var task in tasks)
                if (Failure != null) task.TrySetException(Failure); else task.TrySetResult(Queue.Count != 0);
    }
}
internal sealed class PipeReader<T>(Pipe<T> pipe)
{
    public bool TryRead(out T value)
    {
        lock (pipe)
        {
            if (pipe.Queue.Count == 0) { value = default!; return false; }
            value = pipe.Queue.Dequeue();
            return true;
        }
    }
    public SmallWork<bool> WaitToReadAsync(StopKey token)
    {
        lock (pipe)
        {
            if (token.IsCancellationRequested) return new(Work.FromCanceled<bool>(token));
            if (pipe.Queue.Count != 0) return new(true);
            if (pipe.Complete) return pipe.Failure == null ? new(false) : new(Work.FromException<bool>(pipe.Failure));
            var task = new Promise<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            (pipe.Waiting ??= new()).Add(task);
            if (token.CanBeCanceled)
            {
                var sub = token.Register(() => task.TrySetCanceled(token));
                task.Task.Then(() => sub.Dispose(), false);
            }
            return new(task.Task);
        }
    }
}
internal sealed class PipeWriter<T>(Pipe<T> pipe)
{
    public bool TryWrite(T value)
    {
        lock (pipe)
        {
            if (pipe.Complete || pipe.Queue.Count >= pipe.Capacity) return false;
            pipe.Queue.Enqueue(value);
            pipe.Notify();
            return true;
        }
    }
    public bool TryComplete(Exception? exception)
    {
        lock (pipe)
        {
            if (pipe.Complete) return false;
            pipe.Complete = true;
            pipe.Failure = exception;
            pipe.Notify();
            return true;
        }
    }
}
