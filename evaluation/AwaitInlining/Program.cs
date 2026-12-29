namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private sealed class OwnerContext : SynchronizationContext { }

    private sealed class OwnerScheduler : TaskScheduler
    {
        protected override void QueueTask(Task task) => TryExecuteTask(task);
        protected override bool TryExecuteTaskInline(Task task, bool previouslyQueued) => false;
        protected override IEnumerable<Task> GetScheduledTasks() => Array.Empty<Task>();
    }

    private static readonly AsyncLocal<int> Logical = new();

    private static async ValueTask<bool> Resume(Task signal, int owner)
    {
        await new ValueTask(signal).ConfigureAwait(false);
        // A blocking waiter must not lend its custom context to a continuation
        // that opted out. An ordinary await here would capture it and deadlock.
        if (SynchronizationContext.Current != null || TaskScheduler.Current != TaskScheduler.Default ||
            Logical.Value != 42 || Environment.CurrentManagedThreadId == owner) return false;
        await Task.Yield();
        return Logical.Value == 42 && SynchronizationContext.Current == null;
    }

    private static async Task<bool> Ready()
    {
        var original = SynchronizationContext.Current;
        var scheduler = TaskScheduler.Current;
        await Task.CompletedTask.ConfigureAwait(false);
        return SynchronizationContext.Current == original && TaskScheduler.Current == scheduler;
    }

    private static bool Check()
    {
        Logical.Value = 42;
        var original = SynchronizationContext.Current;
        var scheduler = TaskScheduler.Current;
        if (!Ready().GetAwaiter().GetResult()) return false;
        int owner = Environment.CurrentManagedThreadId;
        for (int i = 0; i < 32; ++i)
        {
            var signal = new TaskCompletionSource<int>();
            var waiter = Resume(signal.Task, owner);
            var producer = new Thread(() => signal.SetResult(1));
            producer.Start();
            bool ok = waiter.GetAwaiter().GetResult();
            producer.Join();
            if (!ok || SynchronizationContext.Current != original ||
                TaskScheduler.Current != scheduler || Logical.Value != 42) return false;
        }
        return true;
    }

    private static int Main()
    {
        SynchronizationContext.SetSynchronizationContext(new OwnerContext());
        bool context = Check();
        SynchronizationContext.SetSynchronizationContext(null);
        bool scheduler = Task.Factory.StartNew(Check, CancellationToken.None,
            TaskCreationOptions.None, new OwnerScheduler()).GetAwaiter().GetResult();
        Console.WriteLine($"context={context} scheduler={scheduler}");
        return context && scheduler ? 0 : 1;
    }
}
