using System.Collections;
using System.Collections.Concurrent;

namespace WindAOT.Managed;

internal sealed class ConcurrentFifo<T> : IProducerConsumerCollection<T>, IReadOnlyCollection<T>
{
    private readonly Queue<T> items;

    public ConcurrentFifo() => items = new();
    public ConcurrentFifo(IEnumerable<T> collection) => items = new(collection);
    public int Count { get { lock (items) return items.Count; } }
    public bool IsEmpty => Count == 0;
    public void Enqueue(T value) { lock (items) items.Enqueue(value); }
    public bool TryDequeue(out T value) { lock (items) return items.TryDequeue(out value!); }
    public bool TryPeek(out T value) { lock (items) return items.TryPeek(out value!); }
    public void Clear() { lock (items) items.Clear(); }
    public T[] ToArray() { lock (items) return items.ToArray(); }
    public void CopyTo(T[] array, int index) => CopyItems(array, index);
    void ICollection.CopyTo(Array array, int index) => CopyItems(array, index);

    private void CopyItems(Array array, int index)
    {
        ArgumentNullException.ThrowIfNull(array);
        if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
        if (array.GetType() == typeof(T[]))
        {
            lock (items) items.CopyTo((T[])array, index);
            return;
        }
        // Array.Copy handles equal element layouts. Other reference arrays
        // require per-element boxing and the destination's runtime type check.
        if (array is not object?[] target) throw new ArgumentException(nameof(array));
        var snapshot = ToArray();
        if (target.Length - index < snapshot.Length) throw new ArgumentException(nameof(array));
        try
        {
            foreach (var item in snapshot) target[index++] = item;
        }
        catch (ArrayTypeMismatchException) { throw new ArgumentException(nameof(array)); }
    }

    // Snapshot when GetEnumerator is called. Readers never hold the queue lock.
    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)ToArray()).GetEnumerator();
    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    bool IProducerConsumerCollection<T>.TryAdd(T value) { Enqueue(value); return true; }
    bool IProducerConsumerCollection<T>.TryTake(out T value) => TryDequeue(out value!);
    bool ICollection.IsSynchronized => false;
    object ICollection.SyncRoot => throw new NotSupportedException();
}

internal sealed class ConcurrentMap<K,V> where K : notnull
{
    private readonly Dictionary<K,V> values = new();
    public int Count { get { lock (values) return values.Count; } }
    public bool IsEmpty => Count == 0;
    public bool ContainsKey(K key) { lock (values) return values.ContainsKey(key); }
    public bool TryAdd(K key, V value) { lock (values) return values.TryAdd(key, value); }
    public bool TryGetValue(K key, out V value) { lock (values) return values.TryGetValue(key, out value!); }
    public V GetOrAdd(K key, V value)
    {
        lock (values)
        {
            if (values.TryGetValue(key, out var hit)) return hit;
            values.Add(key, value);
            return value;
        }
    }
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
