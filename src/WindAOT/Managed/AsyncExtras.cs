using System.Runtime.CompilerServices;

namespace WindAOT.Managed;

// The pool is an allocation optimization only. Both builders have the same
// completion protocol and each suspension retains its own state.
internal struct PooledBuilder<T>
{
    private SmallBuilder<T> inner;
    public static PooledBuilder<T> Create() => new() { inner = SmallBuilder<T>.Create() };
    public readonly SmallWork<T> Task => inner.Task;
    public void Start<M>(ref M machine) where M : IAsyncStateMachine => inner.Start(ref machine);
    public void AwaitUnsafeOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : ICriticalNotifyCompletion where M : IAsyncStateMachine
        => inner.AwaitUnsafeOnCompleted(ref awaiter, ref machine);
    public void SetException(Exception error) => inner.SetException(error);
    public void SetResult(T result) => inner.SetResult(result);
}

internal sealed class SavedFault(Exception exception)
{
    public static SavedFault Capture(Exception e) => new(e);
    public Exception SourceException => exception;
    public void Throw() => throw exception;
    public static void Throw(Exception e) => throw e;
}

internal sealed class Stopped(StopKey token) : OperationCanceledException
{
    internal readonly StopKey Key = token;
}
