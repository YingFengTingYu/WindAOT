using System.Threading.Tasks.Sources;

class Program
{
    static void Main()
    {
        Run(false);
        Run(true);
        PostedContext.Verify();
    }

    static void Run(bool first)
    {
        var scheduler = new Inbox();
        var pending = new Source();
        if (first) pending.Core.SetResult(7);
        var job = Task.Factory.StartNew(() =>
        {
            Console.WriteLine(ReferenceEquals(TaskScheduler.Current, scheduler));
            pending.Core.OnCompleted(static state =>
            {
                var source = (Source)state!;
                ++source.Runs;
                source.Current = TaskScheduler.Current;
            }, pending, pending.Core.Version, ValueTaskSourceOnCompletedFlags.UseSchedulingContext);
        }, CancellationToken.None, TaskCreationOptions.None, scheduler);
        Console.WriteLine(scheduler.Pump());
        if (!job.IsCompleted) throw new InvalidOperationException("job missing");
        job.GetAwaiter().GetResult();
        if (!first) pending.Core.SetResult(7);
        Console.WriteLine(pending.Runs);
        Console.WriteLine(scheduler.Offered);
        Console.WriteLine(scheduler.Pump());
        Console.WriteLine(pending.Runs);
        Console.WriteLine(ReferenceEquals(pending.Current, scheduler));
        Console.WriteLine(scheduler.Pump());
        Console.WriteLine(pending.Core.GetResult(pending.Core.Version));
    }
}

sealed class Source
{
    public ManualResetValueTaskSourceCore<int> Core = new();
    public int Runs;
    public TaskScheduler? Current;
}

sealed class Inbox : TaskScheduler
{
    public int Offered;
    Task? pending;

    protected override IEnumerable<Task>? GetScheduledTasks() => Array.Empty<Task>();
    protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;
    protected override void QueueTask(Task task)
    {
        if (pending != null) throw new InvalidOperationException("queue is full");
        pending = task;
        ++Offered;
    }

    public bool Pump()
    {
        var task = pending;
        pending = null;
        return task != null && TryExecuteTask(task);
    }
}
