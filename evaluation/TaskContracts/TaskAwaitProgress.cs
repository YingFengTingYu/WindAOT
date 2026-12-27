namespace Dn2Cpp.Evaluation;

internal static class TaskAwaitProgress
{
    private static async Task<int> Consume(Task<int> value) => await value;
    private static async Task<int> Configure(ValueTask<int> value) => await value.ConfigureAwait(false);

    internal static void Run()
    {
        Check(TaskCreationOptions.None);
        Check(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    private static void Check(TaskCreationOptions options)
    {
        var input = new TaskCompletionSource<int>(options);
        var manual = new TaskCompletionSource<int>();
        var completed = new TaskCompletionSource<int>();
        var task = Consume(input.Task);
        var value = Configure(new ValueTask<int>(input.Task));
        int calls = 0;
        int owner = Thread.CurrentThread.ManagedThreadId;
        input.Task.ConfigureAwait(false).GetAwaiter().UnsafeOnCompleted(() =>
        {
            Interlocked.Increment(ref calls);
            manual.SetResult(input.Task.GetAwaiter().GetResult());
        });
        Task.CompletedTask.GetAwaiter().OnCompleted(() =>
        {
            Interlocked.Increment(ref calls);
            completed.SetResult(Thread.CurrentThread.ManagedThreadId == owner ? -1 : 73);
        });

        GC.Collect();
        var publisher = new Thread(() => input.SetResult(73));
        publisher.Start();
        // A Wait or GetResult here could drive the registering thread's
        // queue and hide a continuation which never otherwise runs.
        for (int i = 0; i < 500; ++i)
        {
            if (task.IsCompleted && value.IsCompleted && manual.Task.IsCompleted && completed.Task.IsCompleted)
                break;
            Thread.Sleep(10);
        }
        if (!publisher.Join(5000) || !task.IsCompleted || !value.IsCompleted ||
            !manual.Task.IsCompleted || !completed.Task.IsCompleted)
            throw new InvalidOperationException("Task await requires a caller pump");
        if (task.Result != 73 || value.Result != 73 || manual.Task.Result != 73 ||
            completed.Task.Result != 73 || calls != 2)
            throw new InvalidOperationException("Task await delivery");
        Console.WriteLine("uncaptured task awaits " + (int)options);
    }
}
