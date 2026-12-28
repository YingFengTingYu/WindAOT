static class Program
{
    static void Check(bool value, string reason)
    {
        if (!value) throw new Exception(reason);
    }

    static void Wait(WaitHandle signal) => Check(signal.WaitOne(10000), "missing signal");
    static void Join(Thread thread) => Check(thread.Join(10000), "blocked thread");
    static void Done(Task task) => Check(task.Wait(10000) && task.IsCompletedSuccessfully, "disposal failed");

    static void Immediate(CancellationTokenRegistration registration)
    {
        var value = registration.DisposeAsync();
        Check(value.IsCompletedSuccessfully, "expected synchronous completion");
        value.GetAwaiter().GetResult();
    }

    static void FastPaths()
    {
        Immediate(default);
        IAsyncDisposable empty = default(CancellationTokenRegistration);
        Check(empty.DisposeAsync().IsCompletedSuccessfully, "boxed empty registration");
        int count = 0;
        using var source = new CancellationTokenSource();
        var first = source.Token.Register(() => ++count);
        var second = source.Token.Register(() => ++count);
        Check(first.Unregister(), "unregister");
        Immediate(first);
        Immediate(second);
        Immediate(second);
        Check(!second.Unregister() && second.Token == source.Token, "detached registration");
        source.Cancel();
        Check(count == 0, "detached callback ran");
        Immediate(source.Token.Register(() => ++count));
        Check(count == 1, "late callback");
    }

    static async Task Observe(CancellationTokenRegistration registration)
    {
        await registration.DisposeAsync().ConfigureAwait(false);
        Immediate(registration);
    }

    static void Concurrent(bool fault)
    {
        using var source = new CancellationTokenSource();
        using var entered = new ManualResetEvent(false);
        using var release = new ManualResetEvent(false);
        using var start = new ManualResetEvent(false);
        var error = new InvalidOperationException("expected");
        var older = source.Token.Register(() => throw new Exception("withdrawn callback ran"));
        CancellationTokenRegistration reg = default;
        reg = source.Token.Register((_, token) =>
        {
            Check(token == reg.Token, "state and token");
            Immediate(reg);
            entered.Set();
            Wait(release);
            if (fault) throw error;
        }, null);
        Exception? caught = null;
        var cancel = new Thread(() =>
        {
            try { source.Cancel(true); }
            catch (Exception e) { caught = e; }
        }) { IsBackground = true };
        cancel.Start();
        Wait(entered);
        var tasks = new Task[4];
        var workers = new Thread[tasks.Length];
        Task observer;
        try
        {
            Immediate(older);
            Check(!reg.Unregister(), "claimed callback");
            observer = Observe(reg);
            for (int i = 0; i < tasks.Length; ++i)
            {
                int slot = i;
                workers[i] = new Thread(() =>
                {
                    Wait(start);
                    var disposal = (slot & 1) == 0 ? reg.DisposeAsync() : ((IAsyncDisposable)reg).DisposeAsync();
                    tasks[slot] = disposal.AsTask();
                }) { IsBackground = true };
                workers[i].Start();
            }
            start.Set();
            foreach (var worker in workers) Join(worker);
            GC.Collect();
            Check(!observer.IsCompleted, "early continuation");
            foreach (var task in tasks) Check(!task.IsCompleted, "early disposal");
            Check(!ReferenceEquals(tasks[0], tasks[1]), "independent promises");
        }
        finally { release.Set(); }
        Join(cancel);
        Check(ReferenceEquals(caught, fault ? error : null), "cancellation exception");
        foreach (var task in tasks) Done(task);
        Done(observer);
        Immediate(reg);
    }

    sealed class Pump : SynchronizationContext
    {
        public required ManualResetEvent Ready, Release;
        public CancellationTokenRegistration Registration;
        public SendOrPostCallback? Callback;
        public object? State;
        public Exception? Failure;
        public Task? AfterHandoff;

        public override void Send(SendOrPostCallback callback, object? state)
        {
            Immediate(Registration);
            Callback = callback;
            State = state;
            Ready.Set();
            Program.Wait(Release);
            if (Failure != null) throw Failure;
            // The callback ran on the other thread. The sender is no longer
            // the executing thread, and Send itself has not returned yet.
            AfterHandoff = Registration.DisposeAsync().AsTask();
            Check(!AfterHandoff.IsCompleted, "sender still owns the callback");
        }
    }

    static void Transfer(bool reject)
    {
        using var source = new CancellationTokenSource();
        using var ready = new ManualResetEvent(false);
        using var release = new ManualResetEvent(false);
        var pump = new Pump { Ready = ready, Release = release };
        if (reject) pump.Failure = new InvalidOperationException("send");
        var saved = SynchronizationContext.Current;
        int calls = 0;
        try
        {
            SynchronizationContext.SetSynchronizationContext(pump);
            pump.Registration = source.Token.Register(() =>
            {
                Immediate(pump.Registration);
                ++calls;
            }, true);
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }
        Exception? caught = null;
        var worker = new Thread(() =>
        {
            try { source.Cancel(); }
            catch (AggregateException e) { caught = e.InnerException; }
        }) { IsBackground = true };
        worker.Start();
        Wait(ready);
        Task pending;
        try
        {
            pending = pump.Registration.DisposeAsync().AsTask();
            GC.Collect();
            Check(!pending.IsCompleted, "early Send disposal");
            if (!reject) pump.Callback!(pump.State);
        }
        finally { release.Set(); }
        Join(worker);
        Done(pending);
        Check(calls == (reject ? 0 : 1) && ReferenceEquals(caught, pump.Failure), "Send outcome");
        if (!reject) Done(pump.AfterHandoff!);
        Immediate(pump.Registration);
    }

    static void ExitRace()
    {
        using var start = new AutoResetEvent(false);
        using var entered = new AutoResetEvent(false);
        using var release = new AutoResetEvent(false);
        using var done = new AutoResetEvent(false);
        CancellationTokenSource? current = null;
        const int count = 64;
        var worker = new Thread(() =>
        {
            for (int i = 0; i < count; ++i)
            {
                Wait(start);
                current!.Cancel();
                done.Set();
            }
        }) { IsBackground = true };
        worker.Start();
        for (int i = 0; i < count; ++i)
        {
            using var source = new CancellationTokenSource();
            current = source;
            var registration = source.Token.Register(() =>
            {
                entered.Set();
                Wait(release);
            });
            start.Set();
            Wait(entered);
            release.Set();
            var disposal = registration.DisposeAsync().AsTask();
            Wait(done);
            Done(disposal);
        }
        Join(worker);
    }

    static void Main()
    {
        FastPaths();
        Concurrent(false);
        Concurrent(true);
        Transfer(false);
        Transfer(true);
        ExitRace();
        Console.WriteLine("CancellationTokenRegistration.DisposeAsync passed");
    }
}
