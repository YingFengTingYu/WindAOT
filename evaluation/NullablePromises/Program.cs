using System.Runtime.CompilerServices;

enum First { None, Value }
enum Second { None, Value }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static TaskCompletionSource<T?> Create<T>() where T : struct
        => new(TaskCreationOptions.RunContinuationsAsynchronously);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Task<T?> Publish<T>(TaskCompletionSource<T?> promise, T? value) where T : struct
    {
        promise.SetResult(value);
        return promise.Task;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<T>(T value) where T : struct
    {
        var promise = Create<T>();
        if (promise.GetType() != typeof(TaskCompletionSource<T?>)) throw new Exception("promise identity");
        var task = Publish(promise, value);
        if (task.GetType() != typeof(Task<T?>) || !task.Result.HasValue) throw new Exception("task identity");
        if (promise.GetType().GetGenericArguments()[0] != typeof(T?)
            || task.GetType().GetGenericArguments()[0].GetGenericArguments()[0] != typeof(T))
            throw new Exception("reflected arguments");
        if (Publish(Create<T>(), null).Result.HasValue) throw new Exception("default");
    }

    static void Main()
    {
        Check(First.Value);
        Check(Second.Value);
        Check(42);
        Check(42L);
        Check(42.5);
        Console.WriteLine("Nullable task identities passed");
    }
}
