namespace WindAOT.Managed;

internal sealed class WakeTimer : IDisposable
{
    private readonly TimerCallback callback;
    private readonly object? state;
    private long due = -1;
    private long repeat;
    private bool disposed;
    private bool started;

    public WakeTimer(TimerCallback callback) { this.callback = callback; state = this; }
    public WakeTimer(TimerCallback callback, object? state, int dueTime, int period)
    {
        this.callback = callback;
        this.state = state;
        Change(dueTime, period);
    }
    public bool Change(int dueTime, int period) => Change((long)dueTime, period);
    public bool Change(long dueTime, long period)
    {
        if (dueTime < -1 || dueTime > 4294967294L || period < -1 || period > 4294967294L)
            throw new ArgumentOutOfRangeException();
        lock (this)
        {
            if (disposed) return false;
            due = dueTime < 0 ? -1 : Environment.TickCount64 + dueTime;
            repeat = period;
            if (!started && due >= 0)
            {
                started = true;
                Work.Queue(Run);
            }
            Monitor.PulseAll(this);
            return true;
        }
    }
    private void Run()
    {
        while (true)
        {
            lock (this)
            {
                if (disposed || due < 0) { started = false; return; }
                long remaining = due - Environment.TickCount64;
                if (remaining > 0)
                {
                    Monitor.Wait(this, (int)Math.Min(remaining, int.MaxValue));
                    continue;
                }
                due = repeat > 0 ? Environment.TickCount64 + repeat : -1;
            }
            callback(state);
        }
    }
    public void Dispose()
    {
        lock (this) { disposed = true; Monitor.PulseAll(this); }
    }
}

internal sealed class Registration(StopSource source, Action<object?> action, object? state)
{
    internal bool Unregister() => source.Unregister(this);
    internal void Invoke() => action(state);
}
internal readonly struct Subscription(Registration? record) : IDisposable
{
    public bool Unregister() => record != null && record.Unregister();
    public void Dispose() => Unregister();
}

internal readonly struct StopKey(StopSource? origin) : IEquatable<StopKey>
{
    private readonly StopSource? source = origin;
    public StopKey(bool canceled) : this(canceled ? StopSource.AlreadyCanceled : null) { }
    public static StopKey None => default;
    public bool Equals(StopKey other) => source == other.source;
    public override bool Equals(object? obj) => obj is StopKey other && Equals(other);
    public override int GetHashCode() => source?.GetHashCode() ?? 0;
    public static bool operator ==(StopKey left, StopKey right) => left.Equals(right);
    public static bool operator !=(StopKey left, StopKey right) => !left.Equals(right);
    public bool CanBeCanceled => source != null;
    public bool IsCancellationRequested => source != null && source.IsCancellationRequested;
    public void ThrowIfCancellationRequested() { if (IsCancellationRequested) throw new Stopped(this); }
    public Subscription UnsafeRegister(Action<object?> callback, object? state) =>
        source == null ? default : source.Register(callback, state);
    public Subscription Register(Action<object?> callback, object? state) => UnsafeRegister(callback, state);
    public Subscription Register(Action callback) => UnsafeRegister(static state => ((Action)state!).Invoke(), callback);
}

internal sealed class StopSource : IDisposable
{
    private readonly List<Registration> callbacks = new();
    private bool disposed;
    private volatile bool requested;
    private WakeTimer? timer;
    internal static readonly StopSource AlreadyCanceled = new() { requested = true };
    public StopSource() { }
    public StopSource(TimeSpan span) => CancelAfter(span);
    public StopSource(int ms) => CancelAfter(ms);
    public StopKey Token
    {
        get
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            return new StopKey(this);
        }
    }
    public bool IsCancellationRequested => requested;
    public void CancelAfter(TimeSpan span) => CancelAfter(checked((int)(span.Ticks / TimeSpan.TicksPerMillisecond)));
    public void CancelAfter(int ms)
    {
        lock (this)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (requested) return;
            timer ??= new WakeTimer(_ => CancelCore());
            timer.Change(ms, -1);
        }
    }
    internal Subscription Register(Action<object?> action, object? state)
    {
        lock (this)
        {
            if (!requested)
            {
                if (disposed) return default;
                var entry = new Registration(this, action, state);
                callbacks.Add(entry);
                return new Subscription(entry);
            }
        }
        action(state);
        return default;
    }
    internal bool Unregister(Registration callback) { lock (this) return callbacks.Remove(callback); }
    public void Cancel()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        CancelCore();
    }
    private void CancelCore()
    {
        lock (this)
        {
            if (requested || disposed) return;
            requested = true;
            timer?.Dispose();
        }
        List<Exception>? errors = null;
        while (true)
        {
            Registration callback;
            lock (this)
            {
                if (callbacks.Count == 0) break;
                callback = callbacks[callbacks.Count-1];
                callbacks.RemoveAt(callbacks.Count-1);
            }
            try { callback.Invoke(); }
            catch (Exception e) { (errors ??= new()).Add(e); }
        }
        if (errors != null) throw new AggregateException(errors);
    }
    public void Dispose()
    {
        lock (this)
        {
            disposed = true;
            timer?.Dispose();
            callbacks.Clear();
        }
    }
}

internal sealed class Permits(int initial) : IDisposable
{
    private int count = initial;
    private bool disposed;
    public void Wait()
    {
        lock (this)
        {
            while (count == 0 && !disposed) Monitor.Wait(this);
            ObjectDisposedException.ThrowIf(disposed, this);
            --count;
        }
    }
    public int Release()
    {
        lock (this)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            Monitor.Pulse(this);
            return count++;
        }
    }
    public void Dispose() { lock (this) { disposed = true; Monitor.PulseAll(this); } }
}
