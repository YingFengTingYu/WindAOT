using System.Threading.Tasks.Sources;

sealed class Limited : TaskScheduler
{
    public override int MaximumConcurrencyLevel => 1;
    public int Queued;
    protected override IEnumerable<Task> GetScheduledTasks() => Array.Empty<Task>();
    protected override bool TryExecuteTaskInline(Task task, bool queued) => false;
    protected override void QueueTask(Task task)
    {
        Interlocked.Increment(ref Queued);
        ThreadPool.QueueUserWorkItem(_ => TryExecuteTask(task));
    }
}

sealed class OneShot : IValueTaskSource<int>
{
    public ManualResetValueTaskSourceCore<int> Core;
    public int Results, Registrations;
    public int GetResult(short token)
    {
        ++Results;
        return Core.GetResult(token);
    }
    public ValueTaskSourceStatus GetStatus(short token) => Core.GetStatus(token);
    public void OnCompleted(Action<object?> action, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
    {
        ++Registrations;
        Core.OnCompleted(action, state, token, flags);
    }
}

static class Program
{
    static void Check(bool value, string detail)
    {
        if (!value) throw new Exception(detail);
    }

    static async IAsyncEnumerable<string> Items()
    {
        yield return "ab";
        await Task.Yield();
        yield return "xyz";
    }

    static async Task Main()
    {
        var one = new OneShot();
        var copy = new ValueTask<int>(one, one.Core.Version).Preserve();
        Check(one.Registrations == 1, "not armed");
        one.Core.SetResult(17);
        Check(await copy == 17 && await copy == 17 && one.Results == 1, "single consumption");
        Check(default(ValueTask).Preserve().IsCompletedSuccessfully, "default");
        Task pending = Task.Delay(2);
        Check(ReferenceEquals(new ValueTask(pending).Preserve().AsTask(), pending), "task identity");
        Console.WriteLine("Preservation passed");

        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int started = 0, sum = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = 2 };
        var operation = Parallel.ForEachAsync(new[] { 2, 3, 5, 7 }, options, async (n, ct) =>
        {
            if (Interlocked.Increment(ref started) == 2) gate.TrySetResult();
            await gate.Task;
            await Task.Yield();
            Interlocked.Add(ref sum, n);
        });
        await operation.WaitAsync(TimeSpan.FromSeconds(10));
        Check(started == 4 && sum == 17, "parallel sum");
        Console.WriteLine("Parallel workers passed");

        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await Parallel.ForEachAsync(new[] { 4 }, cancellation.Token, static (n, ct) => throw new Exception());
            throw new Exception("not canceled");
        }
        catch (OperationCanceledException e) { Check(e.CancellationToken == cancellation.Token, "token"); }
        try
        {
            await Parallel.ForEachAsync(new[] { 4 }, static (n, ct) => throw new ArgumentException("body"));
            throw new Exception("no failure");
        }
        catch (ArgumentException e) { Check(e.Message == "body", "exception"); }
        int total = 0;
        await Parallel.ForEachAsync(Items(), async (item, ct) =>
        {
            await Task.Yield();
            Interlocked.Add(ref total, item.Length);
        });
        Check(total == 5, "async source");
        Console.WriteLine("Async enumeration and failures passed");

        var limited = new Limited();
        TaskScheduler selected = limited;
        Check(TaskScheduler.Default.MaximumConcurrencyLevel == int.MaxValue && selected.MaximumConcurrencyLevel == 1, "virtual limit");
        int active = 0, finished = 0;
        options.TaskScheduler = selected;
        await Parallel.ForEachAsync(new[] { 1, 2, 3 }, options, async (n, ct) =>
        {
            Check(Interlocked.Increment(ref active) == 1 && TaskScheduler.Current == selected, "wrong scheduler");
            await Task.Delay(1);
            Interlocked.Decrement(ref active);
            Interlocked.Increment(ref finished);
        });
        Check(finished == 3 && limited.Queued >= 1, "scheduler dispatch");
        Console.WriteLine("Limited scheduler passed");
    }
}
