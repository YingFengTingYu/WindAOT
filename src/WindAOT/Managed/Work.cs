using System.Runtime.CompilerServices;

namespace WindAOT.Managed;

// Task state is target-managed data. The monitor protects publication of the
// result, cancellation, exceptions and the registration/completion race.
internal class Work
{
    private int state;  // 0 pending, 1 succeeded, 2 faulted, 3 cancelled
    private Exception? fault;
    private List<Action>? continuations;
    private readonly bool dispatch;
    private static readonly Work complete = new() { state = 1 };
    internal Work(bool dispatch = false) { this.dispatch = dispatch; }

    public static Work CompletedTask => complete;
    public bool IsCompleted => Volatile.Read(ref state) != 0;
    public bool IsCompletedSuccessfully => Volatile.Read(ref state) == 1;
    public bool IsFaulted => Volatile.Read(ref state) == 2;
    public bool IsCanceled => Volatile.Read(ref state) == 3;
    public AggregateException? Exception => IsFaulted ? new AggregateException([fault!]) : null;

    internal static void Queue(Action action) => BackgroundWorker.Submit(action);

    internal void Then(Action action, bool capture)
    {
        var context = capture ? SynchronizationContext.Current : null;
        if (context != null)
        {
            var next = action;
            action = () => context.Post(static x => ((Action)x!).Invoke(), next);
        }
        lock (this)
        {
            if (state == 0)
            {
                (continuations ??= new()).Add(action);
                return;
            }
        }
        Queue(action);
    }

    internal bool Complete(Exception? exception = null, bool canceled = false)
    {
        List<Action>? ready;
        lock (this)
        {
            if (state != 0) return false;
            fault = exception;
            ready = continuations;
            continuations = null;
            Volatile.Write(ref state, canceled ? 3 : exception == null ? 1 : 2);
            Monitor.PulseAll(this);
        }
        if (ready != null)
            foreach (var action in ready)
                if (dispatch) Queue(action); else action();
        return true;
    }
    internal void Finish(bool wrap)
    {
        lock (this)
        {
            while (state == 0) Monitor.Wait(this);
        }
        if (state == 1) return;
        var error = fault ?? new TaskCanceledException();
        if (wrap) throw new AggregateException([error]);
        throw error;
    }

    public void Wait() => Finish(true);

    public bool Wait(int millisecondsTimeout)
    {
        if (millisecondsTimeout < Timeout.Infinite) throw new ArgumentOutOfRangeException(nameof(millisecondsTimeout));
        if (millisecondsTimeout != Timeout.Infinite)
        {
            long deadline = Environment.TickCount64 + millisecondsTimeout;
            lock (this)
            {
                while (state == 0)
                {
                    long remaining = deadline - Environment.TickCount64;
                    if (remaining <= 0) return false;
                    Monitor.Wait(this, (int)remaining);
                }
            }
        }
        // Publication is permanent. Use the same exception wrapping as Wait().
        Finish(true);
        return true;
    }

    public bool Wait(TimeSpan timeout)
    {
        long ms = timeout.Ticks / TimeSpan.TicksPerMillisecond;
        if (ms < Timeout.Infinite || ms > int.MaxValue) throw new ArgumentOutOfRangeException(nameof(timeout));
        return Wait((int)ms);
    }
    public WorkAwaiter GetAwaiter() => new(this, true);
    public ConfiguredWork ConfigureAwait(bool capture) => new(this, capture);
    public static Work<T> FromResult<T>(T value)
    {
        var task = new Work<T>();
        task.Resolve(value);
        return task;
    }
    public static Work<T> FromException<T>(Exception error)
    {
        var task = new Work<T>();
        task.Complete(error);
        return task;
    }
    public static Work<T> FromCanceled<T>(StopKey token)
    {
        if (!token.IsCancellationRequested) throw new ArgumentOutOfRangeException(nameof(token));
        var task = new Work<T>();
        task.Complete(new Stopped(token), true);
        return task;
    }
    public static Work<T> Run<T>(Func<T> fn)
    {
        var task = new Work<T>();
        Queue(() => task.Evaluate(fn));
        return task;
    }
    public static Work Run(Action fn)
    {
        var task = new Work();
        Queue(() => task.Invoke(fn));
        return task;
    }
    internal void Invoke(Action fn)
    {
        try { fn(); Complete(); }
        catch (Exception e) { Complete(e, e is OperationCanceledException); }
    }
    public static Work Delay(int ms)
    {
        if (ms < -1) throw new ArgumentOutOfRangeException(nameof(ms));
        if (ms == 0) return CompletedTask;
        return ms == -1 ? new Work() : Run(() => Thread.Sleep(ms));
    }
    internal bool ShouldRun(StopKey token, TaskContinuationOptions options)
    {
        if (token.IsCancellationRequested) return false;
        var excluded = IsCanceled ? TaskContinuationOptions.NotOnCanceled :
            IsFaulted ? TaskContinuationOptions.NotOnFaulted : TaskContinuationOptions.NotOnRanToCompletion;
        return (options & excluded) == 0;
    }

    public static Work Delay(int millisecondsDelay, StopKey cancellationToken)
        => DelayFor(millisecondsDelay, cancellationToken);

    public static Work Delay(TimeSpan delay)
        => Delay(delay, StopKey.None);

    public static Work Delay(TimeSpan delay, StopKey cancellationToken)
        => DelayFor(delay.Ticks / TimeSpan.TicksPerMillisecond, cancellationToken);

    private static Work DelayFor(long ms, StopKey token)
    {
        if (ms < Timeout.Infinite || ms > 4294967294L)
            throw new ArgumentOutOfRangeException(nameof(ms));
        if (!token.CanBeCanceled && ms <= int.MaxValue) return Delay((int)ms);
        if (token.IsCancellationRequested)
        {
            var canceled = new Work();
            canceled.Complete(new DelayCanceled(token), true);
            return canceled;
        }
        if (ms == 0) return CompletedTask;
        return new DelayRequest(ms, token).Pending;
    }
}

// The token and timer can both win during construction. Create the inactive
// timer first so a synchronous cancellation can dispose it before Change.
// Completion is single-assignment. Nothing sleeps for an infinite delay.
internal sealed class DelayRequest
{
    internal readonly Work Pending = new(dispatch: true);
    private readonly StopKey token;
    private readonly WakeTimer? timer;
    private readonly Subscription subscription;

    internal DelayRequest(long ms, StopKey token)
    {
        this.token = token;
        if (ms != Timeout.Infinite) timer = new WakeTimer(Elapsed);
        subscription = token.Register(Cancel);
        timer?.Change(ms, Timeout.Infinite);
    }

    private void Cancel()
    {
        timer?.Dispose();
        Pending.Complete(new DelayCanceled(token), true);
    }

    private void Elapsed(object? state)
    {
        subscription.Dispose();
        Pending.Complete();
    }
}

internal sealed class DelayCanceled(StopKey token) : TaskCanceledException
{
    internal readonly StopKey Key = token;
}

internal sealed class Work<T> : Work
{
    private T value = default!;
    public Work(bool dispatch = false) : base(dispatch) { }
    internal bool Resolve(T v)
    {
        lock (this)
        {
            if (IsCompleted) return false;
            value = v;
            return Complete();
        }
    }
    internal void Evaluate(Func<T> fn)
    {
        try { Resolve(fn()); }
        catch (Exception e) { Complete(e, e is OperationCanceledException); }
    }
    internal T Read(bool wrap) { Finish(wrap); return value; }
    public T Result => Read(true);
    public new WorkAwaiter<T> GetAwaiter() => new(this, true);
    public new ConfiguredWork<T> ConfigureAwait(bool capture) => new(this, capture);
    public Work ContinueWith(Action<Work<T>> fn, StopKey token, TaskContinuationOptions options, TaskScheduler scheduler)
    {
        var next = new Work();
        Then(() =>
        {
            if (!ShouldRun(token, options)) next.Complete(null, true);
            else if ((options & TaskContinuationOptions.ExecuteSynchronously) != 0) next.Invoke(() => fn(this));
            else Queue(() => next.Invoke(() => fn(this)));
        }, false);
        return next;
    }
    public Work<R> ContinueWith<R>(Func<Work<T>, R> fn, StopKey token, TaskContinuationOptions options, TaskScheduler scheduler)
    {
        var next = new Work<R>();
        Then(() =>
        {
            if (!ShouldRun(token, options)) next.Complete(null, true);
            else if ((options & TaskContinuationOptions.ExecuteSynchronously) != 0) next.Evaluate(() => fn(this));
            else Queue(() => next.Evaluate(() => fn(this)));
        }, false);
        return next;
    }
}

internal sealed class Promise<T>(TaskCreationOptions options)
{
    public Promise() : this(TaskCreationOptions.None) { }
    public Work<T> Task { get; } = new((options & TaskCreationOptions.RunContinuationsAsynchronously) != 0);
    public bool TrySetResult(T result) => Task.Resolve(result);
    public bool TrySetException(Exception e) => Task.Complete(e);
    public bool TrySetCanceled(StopKey token) => Task.Complete(new Stopped(token), true);
    public bool TrySetCanceled() => Task.Complete(null, true);
    public void SetResult(T result) { if (!TrySetResult(result)) throw new InvalidOperationException(); }
}

internal class Fault : Exception
{
    public System.Collections.ObjectModel.ReadOnlyCollection<Exception> InnerExceptions { get; }
    private Fault(string message, System.Collections.ObjectModel.ReadOnlyCollection<Exception> errors)
        : base(message, errors.Count == 0 ? null : errors[0])
    {
        for (int i = 0; i < errors.Count; ++i)
            if (errors[i] == null) throw new ArgumentException(nameof(errors));
        InnerExceptions = errors;
    }
    public Fault(string message, IEnumerable<Exception> errors) : this(message, Array.AsReadOnly(errors.ToArray())) { }
    public Fault(IEnumerable<Exception> errors) : this("One or more errors occurred.", errors) { }
    public Fault(Exception[] errors) : this("One or more errors occurred.", errors) { }
    public Fault(string message, Exception[] errors) : this(message, (IEnumerable<Exception>)errors) { }
}

internal sealed class Resume<T>(T state) where T : IAsyncStateMachine
{
    private T machine = state;
    public void Run() => machine.MoveNext();
}
