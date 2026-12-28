using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;
sealed class Third;
sealed class Nested<T>;

// Even the one-argument registration may run the callback before returning.
readonly struct Immediate : INotifyCompletion
{
    public Immediate GetAwaiter() => this;
    public bool IsCompleted => false;
    public void OnCompleted(Action continuation) => continuation();
    public void GetResult() { }
}

static class Step<T> where T : class
{
    public static int Count;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<int> Read(Task<int> gate, object item)
    {
        int value = await gate.ConfigureAwait(false);
        await Task.Yield();
        if (item is not T)
            throw new ArgumentException("wrong owner");
        return value + ++Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async ValueTask<int> ReadValue(ValueTask<int> gate, object item)
    {
        int value = await gate.ConfigureAwait(false);
        if (item is not T)
            throw new ArgumentException("wrong owner");
        return value + ++Count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<T> Echo(Task<int> gate, T item)
    {
        await gate.ConfigureAwait(false);
        GC.Collect();
        return item;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<bool> Custom(object item)
    {
        await new Immediate();
        return item is T;
    }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static async Task<int> Method<T>(Task<int> first, Task<int> second, object value)
    {
        var a = await first;
        var b = await second;
        return value is T ? a * 101 + b : -1;
    }

    static void Test<T>(T item, object other) where T : class
    {
        var first = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = new TaskCompletionSource<int>();
        var active = Step<T>.Read(first.Task, item);
        var value = Step<T>.ReadValue(new ValueTask<int>(second.Task), item);
        var echo = Step<T>.Echo(second.Task, item);
        var multiple = Method<T>(first.Task, second.Task, item);
        if (active.IsCompleted || value.IsCompleted || multiple.IsCompleted || echo.IsCompleted || Step<T>.Count != 0)
            throw new Exception("A pending operation ran early.");
        GC.Collect();
        first.SetResult(7);
        if (active.GetAwaiter().GetResult() != 8 || Step<T>.Count != 1 || multiple.IsCompleted)
            throw new Exception("The Task continuation used the wrong closed instance.");
        GC.Collect();
        second.SetResult(11);
        if (value.GetAwaiter().GetResult() != 13 || Step<T>.Count != 2
            || multiple.GetAwaiter().GetResult() != 718
            || !ReferenceEquals(echo.GetAwaiter().GetResult(), item)
            || Step<T>.ReadValue(new ValueTask<int>(17), item).GetAwaiter().GetResult() != 20)
            throw new Exception("A continuation lost its task state or statics.");
        if (!Step<T>.Custom(item).GetAwaiter().GetResult() || Step<T>.Custom(other).GetAwaiter().GetResult())
            throw new Exception("Custom awaiter changed its target.");

        var canceled = new TaskCompletionSource<int>();
        var pending = Step<T>.Read(canceled.Task, item);
        canceled.SetCanceled();
        try { _ = pending.GetAwaiter().GetResult(); throw new Exception("Missing cancellation."); }
        catch (OperationCanceledException) { }
        try { _ = Step<T>.Read(first.Task, other).GetAwaiter().GetResult(); throw new Exception("Missing exception."); }
        catch (ArgumentException) { }
        if (Step<T>.Count != 3)
            throw new Exception("A canceled or failed operation changed a static.");
    }

    static void Main()
    {
        var a = new First();
        var b = new Second();
        var gate = new TaskCompletionSource<int>();
        var one = Method<First>(gate.Task, gate.Task, a);
        var two = Method<Second>(gate.Task, gate.Task, a);
        GC.Collect();
        gate.SetResult(5);
        if (one.GetAwaiter().GetResult() != 510 || two.GetAwaiter().GetResult() != -1)
            throw new Exception("Shared gate crossed method identities.");
        Test(a, b);
        Test(b, a);
        Test(new Third(), b);
        Test(new Nested<First>(), new Nested<Second>());
        Console.WriteLine("shared async continuations passed");
    }
}
