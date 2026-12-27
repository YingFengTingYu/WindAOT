using System.Threading.Tasks.Sources;

static class SourceAwaitTests
{
    enum Path
    {
        Manual, Unsafe, NoCapture, UnsafeNoCapture, Captured, UnsafeCaptured,
        Await, AwaitNoCapture, AwaitCaptured, AsTask, AwaitPlain, FromTask,
    }

    public static void Run()
    {
        for (var path = Path.Manual; path <= Path.FromTask; ++path)
        {
            Check(path, false);
            Check(path, true);
        }
    }

    static void Check(Path path, bool ready)
    {
        var original = SynchronizationContext.Current;
        var context = new Inbox();
        var source = new Source();
        var control = new TaskCompletionSource<int>();
        var signal = new TaskCompletionSource<int>();
        if (ready) { source.Finish(); control.SetResult(73); }
        var value = new ValueTask<int>(source, source.Token);
        int calls = 0;
        Task<int> result = signal.Task;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            Action done = () =>
            {
                ++calls;
                signal.SetResult(value.GetAwaiter().GetResult());
            };
            switch (path)
            {
                case Path.Manual: value.GetAwaiter().OnCompleted(done); break;
                case Path.Unsafe: value.GetAwaiter().UnsafeOnCompleted(done); break;
                case Path.NoCapture: value.ConfigureAwait(false).GetAwaiter().OnCompleted(done); break;
                case Path.UnsafeNoCapture: value.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(done); break;
                case Path.Captured: value.ConfigureAwait(true).GetAwaiter().OnCompleted(done); break;
                case Path.UnsafeCaptured: value.ConfigureAwait(true).GetAwaiter().UnsafeOnCompleted(done); break;
                case Path.Await: result = Consume(value); break;
                case Path.AwaitNoCapture: result = Configure(value, false); break;
                case Path.AwaitCaptured: result = Configure(value, true); break;
                case Path.AsTask: result = value.AsTask(); break;
                case Path.AwaitPlain: result = ConsumePlain(new ValueTask(source, source.Token)); break;
                case Path.FromTask: result = Consume(new ValueTask<int>(control.Task)); break;
            }
        }
        finally { SynchronizationContext.SetSynchronizationContext(original); }
        if (!ready)
        {
            if (path == Path.FromTask) control.SetResult(73);
            else source.Finish();
        }

        // A captured continuation must wait for its context. An uncaptured
        // ready continuation can race with this thread on the pool.
        if (context.Posts != 0 && (source.Reads != 0 || result.IsCompleted))
            throw new InvalidOperationException("read before Post");
        GC.Collect();
        context.Pump();
        if (!result.Wait(2000)) throw new InvalidOperationException("dropped continuation");
        Console.WriteLine((int)path + " " + ready + " " + source.Flags + " " + source.Registrations +
            " " + context.Posts + " " + source.Reads + " " + calls + " " + result.GetAwaiter().GetResult());
    }

    static async Task<int> Consume(ValueTask<int> value) => await value;
    static async Task<int> Configure(ValueTask<int> value, bool capture) => await value.ConfigureAwait(capture);
    static async Task<int> ConsumePlain(ValueTask value) { await value; return 73; }

    sealed class Source : IValueTaskSource<int>, IValueTaskSource
    {
        ManualResetValueTaskSourceCore<int> core;
        public int Flags = -1, Registrations, Reads;
        public Source() { core.Reset(); }
        public short Token => core.Version;
        public ValueTaskSourceStatus GetStatus(short token) => core.GetStatus(token);
        public int GetResult(short token) { ++Reads; return core.GetResult(token); }
        void IValueTaskSource.GetResult(short token) { GetResult(token); }
        public void Finish() => core.SetResult(73);

        public void OnCompleted(Action<object?> callback, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
        {
            ++Registrations;
            Flags = (int)flags;
            core.OnCompleted(callback, state, token, flags);
        }
    }
}
