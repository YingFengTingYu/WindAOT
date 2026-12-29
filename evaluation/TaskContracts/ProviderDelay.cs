namespace Dn2Cpp.Evaluation;

internal static class ProviderDelay
{
    private static readonly TimeSpan Delay = TimeSpan.FromTicks(179999);

    private static void Check(bool value, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (!value)
            throw new InvalidOperationException("TimeProvider delay contract failed at " + line);
    }

    private sealed class Tick(TimerCallback callback, object? state) : ITimer
    {
        public int Disposals;
        public void Fire() => callback(state);
        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new InvalidOperationException();
        public void Dispose() => Interlocked.Increment(ref Disposals);
        public ValueTask DisposeAsync() { Dispose(); return default; }
    }

    private sealed class Clock : TimeProvider
    {
        public Tick? Last;
        public Action<Tick>? Creating;
        public TimeSpan Expected = TimeSpan.FromMilliseconds(17);
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Check(ExecutionContext.IsFlowSuppressed());
            Check(dueTime == Expected && period == Timeout.InfiniteTimeSpan);
            Last = new Tick(callback, state);
            Creating?.Invoke(Last);
            return Last;
        }
    }

    private static async Task Wait(TimeProvider clock) => await Task.Delay(Delay, clock);
    private static async Task Wait(TimeProvider clock, CancellationToken token) => await Task.Delay(Delay, clock, token);

    private static void CheckCanceled(Task delay, CancellationToken token)
    {
        try { delay.GetAwaiter().GetResult(); throw new InvalidOperationException(); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == token); }
    }

    private static void Lifecycle()
    {
        var clock = new Clock();
        using var source = new CancellationTokenSource();
        Check(ReferenceEquals(Task.Delay(TimeSpan.Zero, clock), Task.CompletedTask));
        Task infinite = Task.Delay(Timeout.InfiniteTimeSpan, clock, source.Token);
        Check(!infinite.IsCompleted && clock.Last is null);
        Task normal = Wait(clock);
        Check(!normal.IsCompleted && clock.Last!.Disposals == 0 && !ExecutionContext.IsFlowSuppressed());
        GC.Collect();
        clock.Last!.Fire();
        Check(normal.Wait(5000) && clock.Last.Disposals == 1);
        Task canceled = Wait(clock, source.Token);
        Check(!canceled.IsCompleted && clock.Last.Disposals == 0);
        source.Cancel();
        Check(infinite.IsCanceled && clock.Last.Disposals == 1);
        clock.Last.Fire();
        CheckCanceled(canceled, source.Token);
        clock.Last = null;
        Check(Task.Delay(TimeSpan.Zero, clock, source.Token).IsCanceled && clock.Last is null);
        var invalid = TimeSpan.FromMilliseconds(-2);
        try { _ = Task.Delay(invalid, null!, source.Token); throw new InvalidOperationException(); }
        catch (ArgumentNullException e) { Check(e.ParamName == "timeProvider"); }
        try { _ = Task.Delay(invalid, clock, source.Token); throw new InvalidOperationException(); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "delay"); }
        try { _ = Task.Delay(TimeSpan.MaxValue, clock); throw new InvalidOperationException(); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "delay"); }
        clock.Expected = TimeSpan.FromMilliseconds(0xfffffffeL);
        clock.Creating = tick => tick.Fire();
        Check(Task.Delay(clock.Expected, clock).IsCompletedSuccessfully && clock.Last!.Disposals == 1);
        Check(Wait(TimeProvider.System).Wait(5000));
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static Task StartWeak(out WeakReference<Tick> timer)
    {
        var clock = new Clock();
        var task = Task.Delay(Delay, clock);
        timer = new WeakReference<Tick>(clock.Last!);
        clock.Last = null;
        return task;
    }

    private static void Lifetime()
    {
        var delay = StartWeak(out var timer);
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Check(delay.AsyncState is null && !delay.IsCompleted);
        Check(timer.TryGetTarget(out var tick));
        tick!.Fire();
        Check(delay.IsCompletedSuccessfully && tick.Disposals == 1);
    }

    private static void DuringCreation()
    {
        var clock = new Clock { Creating = tick => tick.Fire() };
        Check(Wait(clock).IsCompletedSuccessfully && clock.Last!.Disposals == 1);
        using var source = new CancellationTokenSource();
        clock.Creating = _ => source.Cancel();
        var delay = Task.Delay(Delay, clock, source.Token);
        Check(delay.IsCanceled && clock.Last!.Disposals == 1);
        Check((delay.CreationOptions & TaskCreationOptions.RunContinuationsAsynchronously) != 0);
        CheckCanceled(delay, source.Token);
        clock.Creating = _ => throw new FormatException();
        try { _ = Task.Delay(Delay, clock); throw new InvalidOperationException(); }
        catch (FormatException) { Check(!ExecutionContext.IsFlowSuppressed()); }
    }

    private static void Reentrancy()
    {
        using var source = new CancellationTokenSource();
        var clock = new Clock();
        var delay = Task.Delay(Delay, clock, source.Token);
        Check(delay.CreationOptions == TaskCreationOptions.None);
        var cancel = delay.ContinueWith(_ => source.Cancel(), TaskContinuationOptions.ExecuteSynchronously);
        clock.Last!.Fire();
        Check(cancel.Wait(5000) && source.IsCancellationRequested);
        Check(delay.IsCompletedSuccessfully && clock.Last.Disposals == 1);
    }

    private static void Race()
    {
        for (int i = 0; i < 12; i++)
        {
            using var source = new CancellationTokenSource();
            using var gate = new ManualResetEventSlim();
            var clock = new Clock();
            Task delay = Task.Delay(Delay, clock, source.Token);
            var worker = new Thread(() => { gate.Wait(); source.Cancel(); });
            worker.Start();
            gate.Set();
            clock.Last!.Fire();
            Check(worker.Join(5000));
            if (delay.IsCanceled)
                CheckCanceled(delay, source.Token);
            else
                Check(delay.IsCompletedSuccessfully);
            Check(clock.Last.Disposals == 1);
        }
    }

    internal static void Run()
    {
        Lifecycle();
        Lifetime();
        DuringCreation();
        Reentrancy();
        Race();
        Console.WriteLine("provider delay");
    }
}
