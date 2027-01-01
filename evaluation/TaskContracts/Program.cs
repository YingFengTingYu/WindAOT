using System.Globalization;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Check(bool value)
    {
        if (!value)
            throw new InvalidOperationException("Contract failed.");
    }

    private static void Scalars()
    {
        Func<char, bool> upper = char.IsAsciiHexDigitUpper;
        Func<char, bool> lower = char.IsAsciiHexDigitLower;
        int accepted = 0;
        for (int i = 0; i <= char.MaxValue; i++)
        {
            char c = (char)i;
            bool digit = c >= '0' && c <= '9';
            Check(upper(c) == (digit || c >= 'A' && c <= 'F'));
            Check(lower(c) == (digit || c >= 'a' && c <= 'f'));
            if (char.IsAsciiHexDigitUpper(c) || char.IsAsciiHexDigitLower(c))
                accepted++;
        }
        Console.WriteLine(accepted);
        Lock? gate = null;
        var first = LazyInitializer.EnsureInitialized(ref gate);
        Check(first == LazyInitializer.EnsureInitialized(ref gate));
        lock (first)
            Check(first.IsHeldByCurrentThread);
        Console.WriteLine("lock released");
    }

    private static async Task<(long?, long)> WideResult(long? first, long second)
    {
        await Task.CompletedTask;
        return (first, second);
    }

    private static void ResultWidths()
    {
        var zero = Task.FromResult(default((long, long)));
        Check(ReferenceEquals(zero, Task.FromResult((0L, 0L))));
        Check(!ReferenceEquals(zero, Task.FromResult((0L, 1L))));
        // A nullable Int64 followed by a second Int64 exceeds the BCL's
        // widest cached result. Neither zero nor a nonzero value can alias it.
        var first = WideResult(null, 0);
        var second = WideResult(null, 0);
        Check(!ReferenceEquals(first, second));
        Check(first.Result.Item1 == null && first.Result.Item2 == 0);
        Check(WideResult(17, -23).Result == (17L, -23L));
    }

    private static void Unwrap()
    {
        var outer = new TaskCompletionSource<Task<int>>();
        var inner = new TaskCompletionSource<int>();
        Task<int> joined = outer.Task.Unwrap();
        Check(!joined.IsCompleted);
        outer.SetResult(inner.Task);
        GC.Collect();
        Check(!joined.IsCompleted);
        inner.SetResult(73);
        Console.WriteLine(joined.GetAwaiter().GetResult());
        Check(ReferenceEquals(outer.Task.Unwrap(), inner.Task));

        var failed = new TaskCompletionSource<Task>();
        Task error = failed.Task.Unwrap();
        failed.SetException(new OperationCanceledException());
        Check(error.IsFaulted);
        try { error.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { Console.WriteLine("outer fault"); }

        var fault = new TaskCompletionSource<Task<int>>();
        Task<int> result = fault.Task.Unwrap();
        fault.SetResult(Task.FromException<int>(new ArgumentException()));
        try { result.GetAwaiter().GetResult(); }
        catch (ArgumentException) { Console.WriteLine("inner fault"); }

        var canceled = new TaskCompletionSource<Task<int>>();
        Task<int> cancellation = canceled.Task.Unwrap();
        canceled.SetResult(Task.FromCanceled<int>(new CancellationToken(true)));
        Check(cancellation.IsCanceled);
        var missing = new TaskCompletionSource<Task>();
        Task absent = missing.Task.Unwrap();
        missing.SetResult(null!);
        Check(absent.IsCanceled);
        Console.WriteLine("canceled");

        var pending = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        var last = new TaskCompletionSource();
        Task done = pending.Task.Unwrap();
        pending.SetResult(last.Task);
        Check(!done.IsCompleted);
        last.SetResult();
        Check(done.Wait(5000));

        var nested = new TaskCompletionSource<Task<string>>();
        Task<string> text = nested.Task.Unwrap();
        GC.Collect();
        nested.SetResult(Task.FromResult("inner result"));
        Console.WriteLine(text.GetAwaiter().GetResult());

        var source = new CancellationTokenSource();
        source.Cancel();
        var stopped = new TaskCompletionSource<Task>();
        Task forward = stopped.Task.Unwrap();
        stopped.SetCanceled(source.Token);
        Check(forward.IsCanceled);
        try { forward.GetAwaiter().GetResult(); }
        catch (OperationCanceledException e) { Check(e.CancellationToken == source.Token); }
        source.Dispose();
    }

    private static async Task<bool> Tick(PeriodicTimer timer, CancellationToken token) =>
        await timer.WaitForNextTickAsync(token);

    private static void Timer()
    {
        using var timer = new PeriodicTimer(Timeout.InfiniteTimeSpan);
        Task<bool> tick = Tick(timer, default);
        Check(!tick.IsCompleted);
        try { timer.WaitForNextTickAsync(); }
        catch (InvalidOperationException) { Console.WriteLine("one waiter"); }
        GC.Collect();
        timer.Period = TimeSpan.FromMilliseconds(10);
        Check(tick.Wait(5000) && tick.Result);
        Console.WriteLine("tick");
        using var idle = new PeriodicTimer(Timeout.InfiniteTimeSpan, TimeProvider.System);
        using var source = new CancellationTokenSource();
        Task<bool> canceled = Tick(idle, source.Token);
        source.Cancel();
        try { canceled.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { Console.WriteLine("tick canceled"); }
        Task<bool> stopped = Tick(idle, default);
        idle.Dispose();
        Check(stopped.Wait(5000) && !stopped.Result);
        Console.WriteLine("stopped");
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        ThreadPoolIdentity.Run();
        ResultWidths();
        Scalars();
        Unwrap();
        DelegateCancellation.Run();
        TaskAwaitProgress.Run();
        Timer();
        ProviderDelay.Run();
    }
}
