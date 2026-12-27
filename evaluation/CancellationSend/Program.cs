// Cross-thread cancellation should dispatch through the context saved at
// registration. The test context deliberately executes Send inline.
static class Program
{
    sealed class Context : SynchronizationContext
    {
        public int Sends;
        public bool InSend;
        public Exception? Reject;

        public override void Send(SendOrPostCallback callback, object? state)
        {
            Sends++;
            if (Reject != null) throw Reject;
            InSend = true;
            try { callback(state); }
            finally { InSend = false; }
        }
    }

    static void Main()
    {
        Run("action-false", false, false);
        Run("action-true", false, true);
        Run("state-false", true, false);
        Run("state-true", true, true);
        Run("already-canceled", true, true, early: true);
        Run("disposed", true, true, dispose: true);
        Run("null-context", true, true, install: false);
        Run("send-fails", true, true, reject: true);
        Run("callback-fails", true, true, fail: true);
        Run("direct-fails", true, false, fail: true);
        Run("send-aggregate", true, true, reject: true, aggregate: true);
        Run("callback-aggregate", true, true, fail: true, aggregate: true);
    }

    static void Run(string test, bool stateful, bool ask, bool early = false, bool dispose = false,
                    bool install = true, bool reject = false, bool fail = false, bool aggregate = false)
    {
        var original = new Context();
        var other = new Context();
        var payload = new object();
        var expected = new InvalidOperationException("probe");
        if (reject) original.Reject = expected;
        using var source = new CancellationTokenSource();
        if (early) source.Cancel();
        int calls = 0;
        bool inside = false;
        bool correctState = true;
        void Callback(object? state)
        {
            calls++;
            inside = original.InSend;
            correctState &= ReferenceEquals(payload, state);
            if (fail) throw expected;
        }

        var saved = SynchronizationContext.Current;
        CancellationTokenRegistration registration;
        try
        {
            SynchronizationContext.SetSynchronizationContext(install ? original : null);
            registration = stateful
                ? source.Token.Register(Callback, payload, ask)
                : source.Token.Register(() => Callback(payload), ask);
        }
        finally { SynchronizationContext.SetSynchronizationContext(saved); }

        if (dispose) registration.Dispose();
        string outcome = "ok";
        var worker = new Thread(() =>
        {
            SynchronizationContext.SetSynchronizationContext(other);
            try { source.Cancel(!aggregate); }
            catch (AggregateException e)
            {
                outcome = ReferenceEquals(e.InnerException, expected) ? "aggregate" : "other-aggregate";
            }
            catch (Exception e)
            {
                outcome = ReferenceEquals(e, expected) ? "same" : "other";
            }
            source.Cancel();
        });
        GC.Collect();
        worker.Start();
        if (!worker.Join(15000)) throw new TimeoutException("cancel");
        registration.Dispose();
        Console.Write(test);
        Console.Write(" ");
        Console.Write(calls);
        Console.Write(" ");
        Console.Write(original.Sends);
        Console.Write(" ");
        Console.Write(other.Sends);
        Console.Write(inside ? " send" : " outside");
        Console.Write(correctState ? " state-ok " : " wrong-state ");
        Console.WriteLine(outcome);
    }
}
