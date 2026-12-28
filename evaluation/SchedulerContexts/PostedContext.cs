sealed class PostedContext : SynchronizationContext
{
    SendOrPostCallback? callback;
    object? state;

    public override void Post(SendOrPostCallback d, object? value)
    {
        if (callback != null) throw new Exception("Unexpected second post");
        callback = d;
        state = value;
    }

    void Pump(Task task)
    {
        if (task.IsCompleted || callback == null) throw new Exception("Expected queued task");
        var run = callback;
        callback = null;
        run(state);
        if (!task.IsCompleted) throw new Exception("Missing task execution");
        task.GetAwaiter().GetResult();
    }

    public static void Verify()
    {
        var previous = Current;
        try
        {
            SetSynchronizationContext(null);
            try
            {
                TaskScheduler.FromCurrentSynchronizationContext();
                throw new Exception("Missing context accepted");
            }
            catch (InvalidOperationException) { }

            var context = new PostedContext();
            SetSynchronizationContext(context);
            var scheduler = TaskScheduler.FromCurrentSynchronizationContext();
            if (scheduler.MaximumConcurrencyLevel != 1) throw new Exception("Wrong concurrency level");
            int owner = Environment.CurrentManagedThreadId, runs = 0;
            void Observe()
            {
                if (Environment.CurrentManagedThreadId != owner || Current != context || TaskScheduler.Current != scheduler)
                    throw new Exception("Wrong task context");
                ++runs;
            }

            context.Pump(Task.Factory.StartNew(Observe, CancellationToken.None, TaskCreationOptions.None, scheduler));
            context.Pump(Task.CompletedTask.ContinueWith(_ => Observe(), scheduler));
            var inline = Task.CompletedTask.ContinueWith(_ => Observe(), CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, scheduler);
            if (!inline.IsCompleted || context.callback != null) throw new Exception("Expected inline execution");
            inline.GetAwaiter().GetResult();

            var source = new TaskCompletionSource<int>();
            var posted = source.Task.ContinueWith(t => { Observe(); return t.Result; }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously, scheduler);
            var worker = new Thread(() => source.SetResult(42));
            worker.Start();
            worker.Join();
            context.Pump(posted);
            if (posted.Result != 42 || runs != 4 || TaskScheduler.Current != TaskScheduler.Default)
                throw new Exception("Incorrect dispatch or scheduler restoration");
            Console.WriteLine("Posted and inline tasks passed");
        }
        finally { SetSynchronizationContext(previous); }
    }
}
