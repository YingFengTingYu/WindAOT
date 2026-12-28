using System.Runtime.CompilerServices;

sealed class QueueScheduler : TaskScheduler
{
    private readonly Queue<Task> _tasks = new();
    protected override IEnumerable<Task> GetScheduledTasks() => _tasks;
    protected override bool TryExecuteTaskInline(Task task, bool queued) => false;
    protected override void QueueTask(Task task) => _tasks.Enqueue(task);

    public void Run(Task expected)
    {
        if (!_tasks.TryDequeue(out Task? queued) || queued != expected || !TryExecuteTask(queued))
            throw new InvalidOperationException("wrong scheduler or task");
        expected.GetAwaiter().GetResult();
    }
}

sealed class Signal : TaskCompletionSource
{
    internal Signal() { }
    internal Signal(object state) : base(state, TaskCreationOptions.RunContinuationsAsynchronously) { }
}

sealed class Message<T>(int code) : TaskCompletionSource<T>
{
    public int Code => code;
}

sealed class MyFactory(TaskScheduler scheduler, int code) : TaskFactory<int>(scheduler)
{
    public int Code => code;
}

static class Program
{
    private static TaskFactory<T> Create<T>(TaskScheduler scheduler) => new(scheduler);

    private static void Check(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
    }

    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "PublishUnobservedTaskException")]
    private static extern void Publish(TaskScheduler? unused, object sender, UnobservedTaskExceptionEventArgs e);

    static void Main()
    {
        Check(Task.Factory.Scheduler == null && Task<int>.Factory.Scheduler == null, "static scheduler");
        Check(new TaskFactory().Scheduler == null && new TaskFactory<int>(null).Scheduler == null, "default scheduler");
        using var source = new CancellationTokenSource();
        var scheduler = new QueueScheduler();
        var other = new QueueScheduler();
        const TaskCreationOptions creation = TaskCreationOptions.DenyChildAttach;
        const TaskContinuationOptions continuation = TaskContinuationOptions.PreferFairness;
        var factory = new TaskFactory(source.Token, creation, continuation, scheduler);
        Check(factory.CancellationToken == source.Token && factory.Scheduler == scheduler
            && factory.CreationOptions == creation && factory.ContinuationOptions == continuation, "factory defaults");
        var typed = new TaskFactory<int>(source.Token, creation, continuation, scheduler);
        Check(typed.CancellationToken == source.Token && typed.Scheduler == scheduler
            && typed.CreationOptions == creation && typed.ContinuationOptions == continuation, "typed defaults");
        var derived = new MyFactory(scheduler, 97);
        Check(derived.Code == 97 && derived.Scheduler == scheduler, "derived factory");
        Check(Create<string>(scheduler).GetType() == typeof(TaskFactory<string>)
            && Create<object>(other).GetType() == typeof(TaskFactory<object>), "closed factory types");
        var inherited = new TaskFactory((TaskScheduler?)null);
        Task? child = null;
        var parent = factory.StartNew(() =>
        {
            Check(inherited.Scheduler == null && TaskScheduler.Current == scheduler, "current scheduler");
            child = inherited.StartNew(() => Check(TaskScheduler.Current == scheduler, "inherited scheduler"));
        });
        scheduler.Run(parent);
        scheduler.Run(child!);
        Check(parent.CreationOptions == creation && TaskScheduler.Current == TaskScheduler.Default, "restored scheduler");
        var result = typed.StartNew(state => (int)state! + 2, 40);
        scheduler.Run(result);
        Check(result.Result == 42 && (int)result.AsyncState! == 40, "typed state");
        var hidden = factory.StartNew(() => TaskScheduler.Current == TaskScheduler.Default,
            TaskCreationOptions.HideScheduler);
        scheduler.Run(hidden);
        Check(hidden.Result, "hidden scheduler");
        var tokenOnly = new TaskFactory(source.Token);
        source.Cancel();
        var canceled = tokenOnly.StartNew(static () => 7);
        try { _ = canceled.GetAwaiter().GetResult(); throw new Exception("canceled delegate ran"); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == source.Token, "canceled token"); }
        Check(canceled.IsCanceled, "default cancellation");
        var overridden = factory.StartNew(state => Check(state == other && TaskScheduler.Current == other, "override"),
            other, CancellationToken.None, TaskCreationOptions.None, other);
        other.Run(overridden);
        Check(overridden.CreationOptions == TaskCreationOptions.None, "overridden options");
        try { _ = new TaskFactory((TaskCreationOptions)128, continuation); throw new Exception("bad creation"); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "creationOptions", "creation argument"); }
        try { _ = new TaskFactory<int>(creation, TaskContinuationOptions.OnlyOnFaulted); throw new Exception("bad continuation"); }
        catch (ArgumentOutOfRangeException e) { Check(e.ParamName == "continuationOptions", "continuation argument"); }
        var empty = new Signal();
        var signal = new Signal(other);
        Check(empty.Task.AsyncState == null && signal.Task.AsyncState == other && !signal.Task.IsCompleted, "derived state");
        signal.SetResult();
        Check(signal.Task.IsCompletedSuccessfully, "derived completion");
        var flag = new Message<bool>(711);
        var text = new Message<string>(712);
        Check(flag.TrySetResult(true) && flag.Code == 711 && flag.Task.Result
            && flag.Task.GetType() == typeof(Task<bool>), "derived value result");
        Check(text.TrySetResult("abc") && text.Code == 712 && text.Task.Result == "abc"
            && text.Task.GetType() == typeof(Task<string>), "derived reference result");

        int events = 0;
        EventHandler<UnobservedTaskExceptionEventArgs> handler = (sender, e) =>
        {
            Check(sender == parent, "event sender");
            e.SetObserved();
            events++;
        };
        var args = new UnobservedTaskExceptionEventArgs(new AggregateException("test"));
        TaskScheduler.UnobservedTaskException += handler;
        TaskScheduler.UnobservedTaskException += handler;
        Publish(null, parent, args);
        Check(events == 2 && args.Observed, "duplicate registrations");
        TaskScheduler.UnobservedTaskException -= handler;
        Publish(null, parent, args);
        TaskScheduler.UnobservedTaskException -= handler;
        Publish(null, parent, args);
        Check(events == 3, "event removal");
        Console.WriteLine("Factory defaults and scheduler events passed");
    }
}
