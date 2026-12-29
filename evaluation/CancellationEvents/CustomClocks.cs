using System.Threading;

static class CustomClocks
{
    sealed class ManagedClock : TimeProvider { }

    sealed class Clock : TimeProvider
    {
        public int Creates;
        public bool Suppressed;
        public bool FailCreate;
        public bool Inline;
        public ManualTimer Last = null!;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Creates++;
            Suppressed = ExecutionContext.IsFlowSuppressed();
            if (FailCreate) throw new InvalidOperationException("create");
            Last = new ManualTimer(callback, state, dueTime, period);
            if (Inline) Last.Fire();
            return Last;
        }
    }

    sealed class ManualTimer : ITimer
    {
        readonly TimerCallback callback;
        public readonly object? State;
        public TimeSpan Due, Period;
        public int Changes, Disposals;
        public bool FailChange, FailDispose, FireOnChange;
        public Action? OnDispose;

        public ManualTimer(TimerCallback callback, object? state, TimeSpan due, TimeSpan period)
        {
            this.callback = callback;
            State = state;
            Due = due;
            Period = period;
        }

        public void Fire() => callback(State);

        bool ITimer.Change(TimeSpan dueTime, TimeSpan period)
        {
            Changes++;
            if (FailChange) throw new InvalidOperationException("change");
            Due = dueTime;
            Period = period;
            if (FireOnChange) Fire();
            return false;
        }

        void IDisposable.Dispose()
        {
            Disposals++;
            OnDispose?.Invoke();
            if (FailDispose) throw new InvalidOperationException("dispose");
        }

        public ValueTask DisposeAsync() => throw new InvalidOperationException("async");
    }

    sealed class Derived : CancellationTokenSource
    {
        public object Marker = new();
        public Derived(TimeSpan delay, TimeProvider provider) : base(delay, provider) { }
    }

    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    static void Invalid(Action action, string message)
    {
        try { action(); }
        catch (InvalidOperationException e) when (e.Message == message) { return; }
        throw new Exception(message);
    }

    static void Validate(TimeSpan delay, TimeProvider? provider, string name)
    {
        try { using var source = new CancellationTokenSource(delay, provider!); }
        catch (ArgumentException ex)
        {
            Check(ex.ParamName == name && (name == "delay" ? ex is ArgumentOutOfRangeException
                : ex is ArgumentNullException), "validation");
            return;
        }
        throw new Exception("missing validation");
    }

    static void Boundaries()
    {
        var clock = new Clock();
        Validate(TimeSpan.Zero, null, "timeProvider");
        Validate(TimeSpan.FromMilliseconds(-2), null, "timeProvider");
        Validate(TimeSpan.FromMilliseconds(-2), clock, "delay");
        Validate(TimeSpan.FromMilliseconds(4294967295L), clock, "delay");
        using (var zero = new CancellationTokenSource(TimeSpan.Zero, clock))
            Check(zero.IsCancellationRequested && !zero.TryReset() && clock.Creates == 0, "zero and validation");
        using (var system = new CancellationTokenSource(TimeSpan.FromSeconds(60), TimeProvider.System))
        {
            Check(system.TryReset() && !system.IsCancellationRequested, "system clock");
            system.CancelAfter(25);
            Check(system.Token.WaitHandle.WaitOne(5000), "system callback");
        }
        using (var small = new CancellationTokenSource(TimeSpan.FromTicks(1), clock))
            Check(clock.Last.Due.Ticks == 1 && !small.IsCancellationRequested, "fractional constructor");
        using (var large = new CancellationTokenSource(TimeSpan.FromMilliseconds(4294967294L), clock))
            Check(clock.Last.Due.Ticks == 42949672940000L, "largest allowed");
        using (var managed = new CancellationTokenSource(Timeout.InfiniteTimeSpan, new ManagedClock()))
        {
            Check(!managed.TryReset(), "base provider adapter");
            managed.CancelAfter(25);
            Check(managed.Token.WaitHandle.WaitOne(5000), "base provider callback");
        }
    }

    static void CustomClock()
    {
        var clock = new Clock();
        var source = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        var timer = clock.Last;
        Check(clock.Creates == 1 && clock.Suppressed && !ExecutionContext.IsFlowSuppressed(), "flow");
        Check(ReferenceEquals(timer.State, source) && timer.Due == Timeout.InfiniteTimeSpan
            && timer.Period == Timeout.InfiniteTimeSpan, "timer arguments");
        int called = 0;
        source.Token.Register(() => { Check(timer.Disposals == 1, "timer before callback"); called++; });
        Check(!source.TryReset() && timer.Changes == 0 && timer.Disposals == 0, "reset has no side effects");
        source.CancelAfter(TimeSpan.FromTicks(15001));
        Check(timer.Due.Ticks == 10000 && timer.Changes == 1, "truncate reschedule");
        source.CancelAfter(-1);
        Check(timer.Due == Timeout.InfiniteTimeSpan && !source.TryReset(), "still custom");
        source.CancelAfter(0);
        Check(timer.Due == TimeSpan.Zero && timer.Changes == 3 && !source.IsCancellationRequested, "manual zero");
        var handle = source.Token.WaitHandle;
        timer.OnDispose = () => Check(source.IsCancellationRequested && !handle.WaitOne(0), "ordering");
        timer.Fire();
        Check(called == 1 && !source.TryReset() && handle.WaitOne(0), "first trigger");
        timer.Fire();
        source.CancelAfter(100);
        source.Dispose();
        Check(called == 1 && timer.Disposals == 1 && timer.Changes == 3, "no rearm");
    }

    static void Lifetime()
    {
        var clock = new Clock();
        var derived = new Derived(TimeSpan.FromSeconds(60), clock);
        Check(ReferenceEquals(clock.Last.State, derived) && derived.Marker != null && !derived.TryReset(), "derived");
        var token = derived.Token;
        int count = 0;
        token.Register(() => count++);
        derived.Dispose();
        derived.Dispose();
        Check(clock.Last.Disposals == 1 && !token.IsCancellationRequested, "source dispose");
        clock.Last.Fire();
        Check(token.IsCancellationRequested && count == 0, "late callback after dispose");

        using (ExecutionContext.SuppressFlow())
        {
            using var nested = new CancellationTokenSource(TimeSpan.FromSeconds(2), clock);
            Check(clock.Suppressed && ExecutionContext.IsFlowSuppressed(), "nested suppression");
            clock.Last.FireOnChange = true;
            nested.CancelAfter(1);
            Check(nested.IsCancellationRequested && clock.Last.Disposals == 1, "inline change");
        }
        Check(!ExecutionContext.IsFlowSuppressed(), "restore suppression");
        clock.Inline = true;
        using (var inline = new CancellationTokenSource(TimeSpan.FromSeconds(1), clock))
        {
            Check(inline.IsCancellationRequested, "synchronous callback");
            Check(clock.Last.Disposals == 0, "synchronous create ownership");
        }
        Check(clock.Last.Disposals == 1, "synchronous create disposal");
    }

    static void Exceptions()
    {
        var clock = new Clock { FailCreate = true };
        Invalid(() => new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock), "create");
        Check(!ExecutionContext.IsFlowSuppressed(), "restore on create failure");
        clock.FailCreate = false;
        var source = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        var timer = clock.Last;
        timer.FailChange = true;
        Invalid(() => source.CancelAfter(12), "change");
        timer.FailDispose = true;
        Invalid(source.Dispose, "dispose");
        Check(source.TryReset() && timer.Disposals == 1, "failed disposal leaves source usable");
        source.Dispose();
        using var asyncSource = new CancellationTokenSource(TimeSpan.FromSeconds(42), clock);
        int seen = 0;
        asyncSource.Token.Register(() => seen++);
        asyncSource.CancelAsync().GetAwaiter().GetResult();
        Check(seen == 1 && clock.Last.Disposals == 1, "asynchronous cancellation");
        using var reentrant = new CancellationTokenSource(Timeout.InfiniteTimeSpan, clock);
        clock.Last.OnDispose = reentrant.Dispose;
        reentrant.Token.Register(() => seen++);
        reentrant.Cancel();
        Check(seen == 1 && clock.Last.Disposals == 1, "reentrant source disposal");
    }

    internal static void Run()
    {
        Boundaries();
        CustomClock();
        Lifetime();
        Exceptions();
        Console.WriteLine("Cancellation source custom clocks passed");
    }
}
