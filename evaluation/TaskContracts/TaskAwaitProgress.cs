namespace Dn2Cpp.Evaluation;

internal static class TaskAwaitProgress
{
    private static async Task<int> Consume(Task<int> value) => await value;
    private static async Task<int> Configure(ValueTask<int> value) => await value.ConfigureAwait(false);

    internal static void Run()
    {
        Check(TaskCreationOptions.None);
        Check(TaskCreationOptions.RunContinuationsAsynchronously);
        CheckContinuations(TaskCreationOptions.None);
        CheckContinuations(TaskCreationOptions.RunContinuationsAsynchronously);
        CheckDeepChain();
    }

    private const TaskContinuationOptions Inline = TaskContinuationOptions.ExecuteSynchronously;

    private static void CheckContinuations(TaskCreationOptions options)
    {
        var source = new TaskCompletionSource<int>(options);
        Task input = source.Task;
        int producer = 0, callback = 0, calls = 0;
        Task first = input.ContinueWith(t =>
        {
            callback = Thread.CurrentThread.ManagedThreadId;
            if (t != input || TaskScheduler.Current != TaskScheduler.Default)
                throw new InvalidOperationException("Incorrect continuation context");
            Interlocked.Increment(ref calls);
        }, CancellationToken.None, Inline, TaskScheduler.Default);
        Task second = input.ContinueWith(_ =>
        {
            var inner = new TaskCompletionSource<int>();
            Task joined = Task.WhenAll(inner.Task);
            inner.SetResult(41);
            if (!joined.Wait(2000))
                throw new InvalidOperationException("Blocked nested join");
            Interlocked.Increment(ref calls);
        }, CancellationToken.None, Inline, TaskScheduler.Default);
        Task queued = input.ContinueWith(_ => Interlocked.Increment(ref calls), TaskScheduler.Default);
        Task filtered = input.ContinueWith(_ => Interlocked.Increment(ref calls),
            Inline | TaskContinuationOptions.OnlyOnFaulted);
        var publisher = new Thread(() =>
        {
            producer = Thread.CurrentThread.ManagedThreadId;
            source.SetResult(17);
        });
        publisher.Start();
        if (!publisher.Join(5000)) throw new TimeoutException("Continuation publisher");
        // Do not use Task.Wait here. A native message loop cannot pump the
        // registering thread's private scheduler.
        for (int i = 0; i < 500 && (!first.IsCompleted || !second.IsCompleted || !queued.IsCompleted); ++i)
            Thread.Sleep(10);
        if (!first.IsCompletedSuccessfully || !second.IsCompletedSuccessfully || !queued.IsCompletedSuccessfully
            || !filtered.IsCanceled || calls != 3 || (callback == producer) != (options == TaskCreationOptions.None))
            throw new InvalidOperationException("Default continuation delivery");
        int owner = Thread.CurrentThread.ManagedThreadId;
        var late = source.Task.ContinueWith(t => t.Result + (Thread.CurrentThread.ManagedThreadId == owner ? 1 : 0),
            CancellationToken.None, Inline, TaskScheduler.Default);
        if (!late.IsCompletedSuccessfully || late.Result != 18)
            throw new InvalidOperationException("Late inline registration");
        Console.WriteLine("default continuations " + (int)options);
    }

    private static void CheckDeepChain()
    {
        var source = new TaskCompletionSource<int>();
        Task<int> end = source.Task;
        var registrar = new Thread(() =>
        {
            for (int i = 0; i < 1024; ++i)
                end = end.ContinueWith(t => t.Result + 1, CancellationToken.None, Inline, TaskScheduler.Default);
        });
        registrar.Start();
        if (!registrar.Join(5000)) throw new TimeoutException("Continuation registration");
        GC.Collect();
        source.SetResult(1);
        for (int i = 0; i < 500 && !end.IsCompleted; ++i) Thread.Sleep(10);
        if (!end.IsCompletedSuccessfully || end.Result != 1025)
            throw new InvalidOperationException("Continuation chain lost its registering thread");
        Console.WriteLine("continuation chain");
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
