using System.Runtime.CompilerServices;

static partial class Program
{
    sealed class SourcePool
    {
        Pooled? idle;

        public Pooled Rent()
        {
            Pooled? item = idle;
            idle = null;
            return item ?? new Pooled(this);
        }

        public bool Return(Pooled source)
        {
            if (idle != null || !source.TryReset()) return false;
            idle = source;
            return true;
        }
    }

    sealed class Pooled : CancellationTokenSource
    {
        readonly SourcePool owner;
        public long Cookie = 0x123456789A;
        public int Returns;

        public Pooled(SourcePool owner) => this.owner = owner;

        public void ReleaseNothing() => base.Dispose(false);

        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            Returns++;
            if (!owner.Return(this)) base.Dispose(true);
        }
    }

    sealed class Delayed : CancellationTokenSource
    {
        public Delayed(int delay) : base(delay) { }
        public Delayed(TimeSpan delay) : base(delay) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void DisposeThroughMap(IDisposable source) => source.Dispose();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void DisposeThroughBase(CancellationTokenSource source) => source.Dispose();

    static void ResetSources()
    {
        long active = Timer.ActiveCount;
        var pool = new SourcePool();
        Pooled source = pool.Rent();
        var token = source.Token;
        WaitHandle handle = token.WaitHandle;
        int seen = 0;
        var stale = token.Register(() => seen++);
        source.CancelAfter(60000);
        source.ReleaseNothing();
        Check(Timer.ActiveCount == active + 1 && source.Returns == 0, "base dispose false");
        DisposeThroughMap(source);
        Pooled reused = pool.Rent();
        Check(ReferenceEquals(source, reused) && reused.Returns == 1 && reused.Cookie == 0x123456789A,
            "pooled override and derived fields");
        Check(Timer.ActiveCount == active && token == reused.Token && stale.Token == token
            && ReferenceEquals(handle, reused.Token.WaitHandle) && !handle.WaitOne(0), "reusable state");
        using var old = token.Register(() => seen++);
        Check(!stale.Unregister() && stale.DisposeAsync().IsCompletedSuccessfully, "stale registration");
        DisposeThroughBase(reused);
        Check(ReferenceEquals(pool.Rent(), source) && source.Returns == 2 && !old.Unregister(), "base disposal");
        Check(source.TryReset() && source.TryReset(), "repeated reset");
        using var fresh = token.Register(() => seen += 10);
        stale.Dispose();
        source.Cancel();
        Check(!source.TryReset() && seen == 10 && handle.WaitOne(0), "cancel after reuse");
        source.Dispose();
        Check(source.Returns == 3 && !ReferenceEquals(pool.Rent(), source), "canceled source returned");
        Disposed(() => source.TryReset());
        Disposed(() => _ = source.Token);

        var dead = new CancellationTokenSource();
        dead.Dispose();
        Disposed(() => dead.TryReset());
        using (var delayed = new Delayed(60000))
        {
            Check(delayed.TryReset() && Timer.ActiveCount == active, "disarm constructor timer");
            delayed.CancelAfter(30);
            Check(delayed.Token.WaitHandle.WaitOne(5000) && !delayed.TryReset(), "timer after reset");
        }
        using (var immediate = new Delayed(TimeSpan.Zero))
            Check(immediate.IsCancellationRequested && !immediate.TryReset(), "initial cancellation");

        using var parent = new CancellationTokenSource();
        using var detached = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
        var delay = Task.Delay(30, parent.Token);
        Check(parent.TryReset(), "detach prior cancellation edges");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(parent.Token);
        Check(linked.TryReset(), "keep incoming cancellation edge");
        parent.Cancel();
        delay.GetAwaiter().GetResult();
        Check(!detached.IsCancellationRequested && linked.IsCancellationRequested, "linked source reset");
        Console.WriteLine("Cancellation source reuse passed");
    }
}
