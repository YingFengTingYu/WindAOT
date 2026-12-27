static class Program
{
    sealed class Inbox : SynchronizationContext
    {
        public int Sends;
        public int Posts;
        public override void Send(SendOrPostCallback d, object? state)
        {
            ++Sends;
            d(state);
        }
        public override void Post(SendOrPostCallback d, object? state) => ++Posts;
    }

    sealed class Pump : SynchronizationContext, IDisposable
    {
        public readonly ManualResetEvent Ready = new(false);
        public readonly ManualResetEvent Done = new(false);
        public SendOrPostCallback? Callback;
        public object? State;
        public override void Send(SendOrPostCallback d, object? state)
        {
            Callback = d;
            State = state;
            Ready.Set();
            Program.Wait(Done);
        }
        public void Dispose()
        {
            Ready.Dispose();
            Done.Dispose();
        }
    }

    static void Wait(WaitHandle handle)
    {
        if (!handle.WaitOne(10000)) throw new TimeoutException("signal");
    }

    static void Join(Thread worker)
    {
        if (!worker.Join(10000)) throw new TimeoutException("join");
    }

    static void Main()
    {
        var original = SynchronizationContext.Current;
        try
        {
            Transfer();
            Mixed();
            Exceptions();
            Race();
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
    }

    static void Transfer()
    {
        using var source = new CancellationTokenSource();
        using var pump = new Pump();
        using var started = new ManualResetEvent(false);
        using var returned = new ManualResetEvent(false);
        var owner = Thread.CurrentThread;
        var value = new object();
        int calls = 0;
        bool correct = false;
        CancellationTokenRegistration registration = default;
        SynchronizationContext.SetSynchronizationContext(pump);
        using var older = source.Token.Register(() => calls += 10, true);
        registration = source.Token.Register(payload =>
        {
            ++calls;
            correct = ReferenceEquals(Thread.CurrentThread, owner) && ReferenceEquals(payload, value);
            registration.Dispose();
        }, value, true);
        SynchronizationContext.SetSynchronizationContext(null);
        var cancel = new Thread(() => source.Cancel(true)) { IsBackground = true };
        cancel.Start();
        Wait(pump.Ready);
        bool removed = older.Unregister() && !older.Unregister() && !registration.Unregister();
        var dispose = new Thread(() =>
        {
            started.Set();
            registration.Dispose();
            returned.Set();
        }) { IsBackground = true };
        dispose.Start();
        Wait(started);
        bool waited = !returned.WaitOne(30);
        GC.Collect();
        try { pump.Callback!(pump.State); }
        finally { pump.Done.Set(); }
        Join(cancel);
        Join(dispose);
        Console.WriteLine(removed && waited && calls == 1 && correct && registration.Token == source.Token
            ? "pump ok" : "pump failed");
    }

    static void Mixed()
    {
        using var source = new CancellationTokenSource();
        var first = new Inbox();
        var second = new Inbox();
        int trace = 0;
        SynchronizationContext.SetSynchronizationContext(first);
        using var one = source.Token.Register(() => trace = trace * 10 + 1, true);
        using var two = source.Token.Register(() => trace = 999, true);
        SynchronizationContext.SetSynchronizationContext(second);
        using var direct = source.Token.Register(() => trace = trace * 10 + 3, false);
        Action<object?> pair = obj => trace = trace * 10 + (obj == null ? 4 : 9);
        pair += _ =>
        {
            trace = trace * 10 + 5;
            if (!two.Unregister()) trace = 999;
        };
        using var three = source.Token.Register(pair, null, true);
        SynchronizationContext.SetSynchronizationContext(null);
        GC.Collect();
        source.Cancel();
        Console.WriteLine(trace == 4531 && first.Sends == 1 && second.Sends == 1 && first.Posts + second.Posts == 0
            ? "lifo ok" : "lifo failed");
        using var plain = new CancellationTokenSource();
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var item = plain.Token.Register(() => ++trace, true);
        SynchronizationContext.SetSynchronizationContext(null);
        plain.Cancel();
        Console.WriteLine(trace == 4532 ? "base ok" : "base failed");
    }

    static void Exceptions()
    {
        int rejects = 0;
        try { CancellationToken.None.Register((Action)null!, true); }
        catch (ArgumentNullException e) { if (e.ParamName == "callback") ++rejects; }
        try { CancellationToken.None.Register((Action<object?>)null!, null, true); }
        catch (ArgumentNullException e) { if (e.ParamName == "callback") ++rejects; }
        Console.WriteLine(rejects == 2 ? "null ok" : "null failed");
        using var source = new CancellationTokenSource();
        var context = new Inbox();
        SynchronizationContext.SetSynchronizationContext(context);
        int calls = 0;
        var error = new InvalidOperationException();
        using var older = source.Token.Register(() => ++calls, true);
        using var newer = source.Token.Register(() => throw error, true);
        SynchronizationContext.SetSynchronizationContext(null);
        bool same = false;
        try { source.Cancel(true); }
        catch (InvalidOperationException e) { same = ReferenceEquals(e, error); }
        Console.WriteLine(calls == 0 && same && context.Sends == 1 ? "throw-first ok" : "throw-first failed");
        Console.WriteLine(older.Unregister() ? "older pending" : "older gone");
        using var revoked = new CancellationTokenSource();
        var token = revoked.Token;
        SynchronizationContext.SetSynchronizationContext(context);
        using var pending = token.Register(_ => ++calls, null, true);
        revoked.Dispose();
        using var late = token.Register(() => ++calls, true);
        SynchronizationContext.SetSynchronizationContext(null);
        Console.WriteLine(pending.Token == token && pending.Unregister() && !pending.Unregister()
            && !late.Unregister() && calls == 0 ? "disposed ok" : "disposed failed");
    }

    static void Race()
    {
        bool good = true;
        for (int i = 0; i < 48; i++)
        {
            using var source = new CancellationTokenSource();
            using var start = new ManualResetEvent(false);
            var context = new Inbox();
            int calls = 0;
            bool inline = false;
            var owner = Thread.CurrentThread;
            var worker = new Thread(() =>
            {
                Wait(start);
                source.Cancel(true);
            }) { IsBackground = true };
            worker.Start();
            SynchronizationContext.SetSynchronizationContext(context);
            if ((i & 1) != 0) start.Set();
            using var reg = source.Token.Register(() =>
            {
                ++calls;
                inline = ReferenceEquals(Thread.CurrentThread, owner);
            }, true);
            if ((i & 1) == 0) start.Set();
            SynchronizationContext.SetSynchronizationContext(null);
            if ((i & 7) == 0) GC.Collect();
            Join(worker);
            if (calls != 1 || context.Posts != 0 || context.Sends != (inline ? 0 : 1)) good = false;
        }
        Console.WriteLine(good ? "race ok" : "race failed");
    }
}
