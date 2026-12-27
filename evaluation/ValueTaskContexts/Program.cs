using System.Threading;
using System.Threading.Tasks.Sources;

static class Program
{
    static void Main()
    {
        var initial = SynchronizationContext.Current;
        try
        {
            SourceAwaitTests.Run();
            Run(false, false, false);
            Run(true, false, false);
            Run(false, true, true);
            Run(true, true, true);
            WithoutCapture(false);
            WithoutCapture(true);
            ThrowingPost(false);
            ThrowingPost(true);
            ThrowingCallback(false);
            ThrowingCallback(true);
        }
        finally { SynchronizationContext.SetSynchronizationContext(initial); }
    }

    static void Run(bool completedFirst, bool runAsync, bool flow)
    {
        var context = new Inbox();
        var other = new Inbox();
        var core = new ManualResetValueTaskSourceCore<int> { RunContinuationsAsynchronously = runAsync };
        var state = new State();
        var flags = ValueTaskSourceOnCompletedFlags.UseSchedulingContext;
        if (flow) flags |= ValueTaskSourceOnCompletedFlags.FlowExecutionContext;
        if (completedFirst) core.SetResult(73);
        SynchronizationContext.SetSynchronizationContext(context);
        core.OnCompleted(Complete, state, core.Version, flags);
        SynchronizationContext.SetSynchronizationContext(other);
        if (!completedFirst) core.SetResult(73);
        Console.WriteLine(context.Posts);
        Console.WriteLine(other.Posts);
        Console.WriteLine(state.Count);
        GC.Collect();
        context.Pump();
        context.Pump();
        Console.WriteLine(state.Count);
        Console.WriteLine(core.GetResult(core.Version));
    }

    static void Complete(object? arg) => ((State)arg!).Count++;

    static void WithoutCapture(bool flow)
    {
        var context = new Inbox();
        var core = new ManualResetValueTaskSourceCore<int>();
        var state = new State();
        SynchronizationContext.SetSynchronizationContext(context);
        core.OnCompleted(Complete, state, core.Version, flow
            ? ValueTaskSourceOnCompletedFlags.FlowExecutionContext
            : ValueTaskSourceOnCompletedFlags.None);
        core.SetResult(42);
        Console.WriteLine(context.Posts);
        Console.WriteLine(state.Count);
        Console.WriteLine(core.GetResult(core.Version));
    }

    static void ThrowingPost(bool completedFirst)
    {
        var core = new ManualResetValueTaskSourceCore<int>();
        var context = new Inbox { Reject = true };
        var state = new State();
        if (completedFirst) core.SetResult(7);
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            core.OnCompleted(Complete, state, core.Version, ValueTaskSourceOnCompletedFlags.UseSchedulingContext);
            if (!completedFirst) core.SetResult(7);
            Console.WriteLine("dropped post");
        }
        catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
        Console.WriteLine(context.Posts);
        Console.WriteLine(state.Count);
    }

    static void ThrowingCallback(bool completedFirst)
    {
        var core = new ManualResetValueTaskSourceCore<int>();
        var context = new Inbox();
        var state = new State();
        if (completedFirst) core.SetException(new InvalidOperationException("source"));
        SynchronizationContext.SetSynchronizationContext(context);
        Action<object?> callback = Complete;
        callback += Throw;
        core.OnCompleted(callback, state, core.Version, ValueTaskSourceOnCompletedFlags.UseSchedulingContext);
        if (!completedFirst) core.SetException(new InvalidOperationException("source"));
        try { context.Pump(); Console.WriteLine("dropped callback"); }
        catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
        Console.WriteLine(context.Posts);
        Console.WriteLine(state.Count);
        try { Console.WriteLine(core.GetResult(core.Version)); }
        catch (InvalidOperationException error) { Console.WriteLine(error.Message); }
    }

    static void Throw(object? _) => throw new InvalidOperationException("callback");
}

sealed class State { public int Count; }

sealed class Inbox : SynchronizationContext
{
    public int Posts;
    public bool Reject;
    SendOrPostCallback? action;
    object? payload;

    public override void Post(SendOrPostCallback d, object? state)
    {
        ++Posts;
        if (Reject) throw new InvalidOperationException("post");
        if (action != null) throw new InvalidOperationException("duplicate post");
        action = d;
        payload = state;
    }

    public void Pump()
    {
        var pending = action;
        action = null;
        pending?.Invoke(payload);
    }
}
