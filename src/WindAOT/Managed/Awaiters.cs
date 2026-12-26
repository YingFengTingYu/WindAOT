using System.Runtime.CompilerServices;

namespace WindAOT.Managed;

internal readonly struct ConfiguredWork(Work task, bool capture)
{
    public ConfiguredWorkAwaiter GetAwaiter() => new(task, capture);
}

internal readonly struct WorkAwaiter(Work task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public void GetResult() => task.Finish(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct ConfiguredWorkAwaiter(Work task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public void GetResult() => task.Finish(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal struct WorkBuilder
{
    private Work task;
    public static WorkBuilder Create() => new() { task = new Work() };
    public readonly Work Task => task;
    public void Start<M>(ref M machine) where M : IAsyncStateMachine => machine.MoveNext();
    public void AwaitUnsafeOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : ICriticalNotifyCompletion where M : IAsyncStateMachine
        => awaiter.UnsafeOnCompleted(new Resume<M>(machine).Run);
    public void AwaitOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : INotifyCompletion where M : IAsyncStateMachine
        => awaiter.OnCompleted(new Resume<M>(machine).Run);
    public void SetException(Exception error) => task.Complete(error, error is OperationCanceledException);
    public void SetResult() => task.Complete();
}

internal readonly struct ConfiguredSmall(Work task, bool capture)
{
    public ConfiguredSmallAwaiter GetAwaiter() => new(task, capture);
}

internal readonly struct SmallAwaiter(Work task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public void GetResult() => task.Finish(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct ConfiguredSmallAwaiter(Work task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public void GetResult() => task.Finish(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct SmallWork
{
    private readonly Work? task;
    public SmallWork(Work task) => this.task = task;
    public static SmallWork CompletedTask => default;
    public Work AsTask() => task ?? Work.CompletedTask;
    public bool IsCompleted => task == null || task.IsCompleted;
    public bool IsCompletedSuccessfully => task == null || task.IsCompletedSuccessfully;
    public SmallAwaiter GetAwaiter() => new(AsTask(), true);
    public ConfiguredSmall ConfigureAwait(bool capture) => new(AsTask(), capture);
}

internal struct SmallBuilder
{
    private Work task;
    public static SmallBuilder Create() => new() { task = new Work() };
    public readonly SmallWork Task => new(task);
    public void Start<M>(ref M machine) where M : IAsyncStateMachine => machine.MoveNext();
    public void AwaitUnsafeOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : ICriticalNotifyCompletion where M : IAsyncStateMachine
        => awaiter.UnsafeOnCompleted(new Resume<M>(machine).Run);
    public void AwaitOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : INotifyCompletion where M : IAsyncStateMachine
        => awaiter.OnCompleted(new Resume<M>(machine).Run);
    public void SetException(Exception error) => task.Complete(error, error is OperationCanceledException);
    public void SetResult() => task.Complete();
}

internal readonly struct ConfiguredWork<T>(Work<T> task, bool capture)
{
    public ConfiguredWorkAwaiter<T> GetAwaiter() => new(task, capture);
}

internal readonly struct WorkAwaiter<T>(Work<T> task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public T GetResult() => task.Read(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct ConfiguredWorkAwaiter<T>(Work<T> task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public T GetResult() => task.Read(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal struct WorkBuilder<T>
{
    private Work<T> task;
    public static WorkBuilder<T> Create() => new() { task = new Work<T>() };
    public readonly Work<T> Task => task;
    public void Start<M>(ref M machine) where M : IAsyncStateMachine => machine.MoveNext();
    public void AwaitUnsafeOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : ICriticalNotifyCompletion where M : IAsyncStateMachine
        => awaiter.UnsafeOnCompleted(new Resume<M>(machine).Run);
    public void AwaitOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : INotifyCompletion where M : IAsyncStateMachine
        => awaiter.OnCompleted(new Resume<M>(machine).Run);
    public void SetException(Exception error) => task.Complete(error, error is OperationCanceledException);
    public void SetResult(T value) => task.Resolve(value);
}

internal readonly struct ConfiguredSmall<T>(Work<T> task, bool capture)
{
    public ConfiguredSmallAwaiter<T> GetAwaiter() => new(task, capture);
}

internal readonly struct SmallAwaiter<T>(Work<T> task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public T GetResult() => task.Read(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct ConfiguredSmallAwaiter<T>(Work<T> task, bool capture) : ICriticalNotifyCompletion
{
    public bool IsCompleted => task.IsCompleted;
    public T GetResult() => task.Read(false);
    public void OnCompleted(Action action) => task.Then(action, capture);
    public void UnsafeOnCompleted(Action action) => task.Then(action, capture);
}

internal readonly struct SmallWork<T>
{
    private readonly Work<T>? task;
    public SmallWork(Work<T> task) => this.task = task;
    public SmallWork(T value) => task = Work.FromResult(value);
    public Work<T> AsTask() => task ?? Work.FromResult(default(T)!);
    public bool IsCompleted => task == null || task.IsCompleted;
    public bool IsCompletedSuccessfully => task == null || task.IsCompletedSuccessfully;
    public SmallAwaiter<T> GetAwaiter() => new(AsTask(), true);
    public ConfiguredSmall<T> ConfigureAwait(bool capture) => new(AsTask(), capture);
}

internal struct SmallBuilder<T>
{
    private Work<T> task;
    public static SmallBuilder<T> Create() => new() { task = new Work<T>() };
    public readonly SmallWork<T> Task => new(task);
    public void Start<M>(ref M machine) where M : IAsyncStateMachine => machine.MoveNext();
    public void AwaitUnsafeOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : ICriticalNotifyCompletion where M : IAsyncStateMachine
        => awaiter.UnsafeOnCompleted(new Resume<M>(machine).Run);
    public void AwaitOnCompleted<A, M>(ref A awaiter, ref M machine)
        where A : INotifyCompletion where M : IAsyncStateMachine
        => awaiter.OnCompleted(new Resume<M>(machine).Run);
    public void SetException(Exception error) => task.Complete(error, error is OperationCanceledException);
    public void SetResult(T value) => task.Resolve(value);
}
