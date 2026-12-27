namespace Dn2Cpp.Evaluation;

internal static class DelegateCancellation
{
    private enum Outcome { ThrowIfCanceled, OtherToken, NotCanceled, Fault, Return, NoToken, MatchingToken }

    private static void Verify(Task task, bool canceled, Exception? thrown, CancellationToken token,
        bool returnedCanceled = false)
    {
        Exception? observed = null;
        try { task.GetAwaiter().GetResult(); }
        catch (Exception e) { observed = e; }
        if (task.IsCanceled != canceled || task.IsFaulted != (!canceled && thrown != null) ||
            (returnedCanceled ? observed is not TaskCanceledException : !ReferenceEquals(thrown, observed)) ||
            (observed is OperationCanceledException oce && oce.CancellationToken != token))
            throw new InvalidOperationException("Incorrect delegate status, exception identity or token.");
    }

    private static void Scheduled(int kind, Outcome outcome)
    {
        using var source = new CancellationTokenSource();
        using var other = new CancellationTokenSource();
        CancellationToken token = source.Token;
        Exception? thrown = null;
        bool entered = false;
        Action action = () =>
        {
            entered = true;
            try
            {
                if (outcome != Outcome.NotCanceled) source.Cancel();
                switch (outcome)
                {
                    case Outcome.ThrowIfCanceled: token.ThrowIfCancellationRequested(); break;
                    case Outcome.OtherToken:
                        other.Cancel();
                        other.Token.ThrowIfCancellationRequested();
                        break;
                    case Outcome.NotCanceled:
                    case Outcome.MatchingToken: throw new OperationCanceledException(token);
                    case Outcome.Fault: throw new InvalidOperationException();
                    case Outcome.NoToken: throw new OperationCanceledException();
                    case Outcome.Return: break;
                }
            }
            catch (Exception e) { thrown = e; throw; }
        };
        Task task;
        switch (kind)
        {
            case 0: task = Task.Run(action, token); break;
            case 1: task = Task.Factory.StartNew(action, token, TaskCreationOptions.None, TaskScheduler.Default); break;
            case 2: task = Task.CompletedTask.ContinueWith(_ => action(), token,
                TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); break;
            default: task = new Task(action, token); task.Start(); break;
        }
        // Read the captured exception only after the delegate has finished.
        try { task.GetAwaiter().GetResult(); }
        catch (Exception) { }
        if (!entered || (thrown == null) != (outcome == Outcome.Return))
            throw new InvalidOperationException("Unexpected delegate invocation.");
        Verify(task, outcome is Outcome.ThrowIfCanceled or Outcome.MatchingToken, thrown,
            outcome == Outcome.OtherToken ? other.Token : outcome == Outcome.NoToken ? default : token);
    }

    private static void Unwrapped(int mode)
    {
        var canceled = new CancellationToken(true);
        Exception error = mode == 3 ? new InvalidOperationException() :
            mode == 4 ? new OperationCanceledException(canceled) : new OperationCanceledException();
        Func<Task> plain = () => mode switch
        {
            1 => Task.FromException(error),
            2 => Task.FromCanceled(canceled),
            _ => throw error
        };
        Func<Task<int>> typed = () => mode switch
        {
            1 => Task.FromException<int>(error),
            2 => Task.FromCanceled<int>(canceled),
            _ => throw error
        };
        // Task.Run handles an OCE from the outer delegate specially. A faulted
        // inner task and a faulted outer task passed to Unwrap stay faulted.
        var token = mode is 2 or 4 ? canceled : default;
        Verify(Task.Run(plain), mode is 0 or 2 or 4, error, token, mode == 2);
        Verify(Task.Run(typed), mode is 0 or 2 or 4, error, token, mode == 2);
        Verify(Task.Factory.StartNew(plain).Unwrap(), mode == 2, error, token, mode == 2);
        Verify(Task.Factory.StartNew(typed).Unwrap(), mode == 2, error, token, mode == 2);
    }

    public static void Run()
    {
        for (int kind = 0; kind < 4; kind++)
            for (var outcome = Outcome.ThrowIfCanceled; outcome <= Outcome.MatchingToken; outcome++)
                Scheduled(kind, outcome);
        for (int mode = 0; mode < 5; mode++)
            Unwrapped(mode);
        Console.WriteLine("delegate cancellation");
    }
}
