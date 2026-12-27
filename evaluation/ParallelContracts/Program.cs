using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;

static void Check(bool condition)
{
    if (!condition) throw new InvalidOperationException("Parallel contract failed.");
}

static IEnumerable<int> Entries(Action disposed)
{
    try
    {
        for (int i = 0; i < 16; i++) yield return i;
    }
    finally { disposed(); }
}

static IEnumerable<int> Broken(Action disposed)
{
    try { yield return 1; throw new FormatException(); }
    finally { disposed(); }
}

static void ExpectCanceled(CancellationToken token, Action action)
{
    try { action(); }
    catch (OperationCanceledException e)
    {
        Check(e.CancellationToken == token);
        return;
    }
    throw new InvalidOperationException("Missing cancellation.");
}

int released = 0, sum = 0;
Check(Parallel.ForEach(Entries(() => released++), i => Interlocked.Add(ref sum, i)).IsCompleted);
Check(released == 1 && sum == 120);
var options = new ParallelOptions { MaxDegreeOfParallelism = 1 };
Check(options.TaskScheduler == TaskScheduler.Default);
try
{
    Parallel.ForEach(Broken(() => released++), options, _ => { });
    Check(false);
}
catch (AggregateException ex)
{
    Check(ex.InnerExceptions.Count == 1 && ex.InnerException is FormatException && released == 2);
}
Console.WriteLine("Enumeration and iterator fault passed");

options.TaskScheduler = null;
Check(options.TaskScheduler is null);
using var cancel = new CancellationTokenSource();
options.CancellationToken = cancel.Token;
int disposed = 0, calls = 0;
ExpectCanceled(cancel.Token, () => Parallel.ForEach(Entries(() => disposed++), options, i =>
{
    calls++;
    cancel.Cancel();
}));
Check(calls == 1 && disposed == 1);
ExpectCanceled(cancel.Token, () => Parallel.ForEach(Entries(() => disposed++), options, _ => calls++));
Check(Parallel.For(0, 0, options, _ => calls++).IsCompleted);
ExpectCanceled(cancel.Token, () => Parallel.For(0, 1, options, _ => calls++));
ExpectCanceled(cancel.Token, () => Parallel.ForEach(Array.Empty<int>(), options, _ => calls++));
ExpectCanceled(cancel.Token, () => Parallel.Invoke(options, new Action[] { null! }));
Check(calls == 1 && disposed == 1);
Console.WriteLine("Cancellation and disposal passed");

using var other = new CancellationTokenSource();
options.CancellationToken = other.Token;
options.TaskScheduler = TaskScheduler.Default;
try
{
    Parallel.ForEach(new int[3], options, _ => cancel.Token.ThrowIfCancellationRequested());
    Check(false);
}
catch (AggregateException errors)
{
    Check(errors.InnerExceptions.Count == 1 && errors.InnerException is OperationCanceledException e
        && e.CancellationToken == cancel.Token);
}

// Two in-flight iterations must both be observed even if one cancels.
options.MaxDegreeOfParallelism = 2;
using var both = new ManualResetEvent(false);
var fault = new FormatException();
int active = 0, started = 0;
try
{
    Parallel.ForEach(Entries(() => disposed++), options, _ =>
    {
        Interlocked.Increment(ref active);
        try
        {
            if (Interlocked.Increment(ref started) == 2)
            {
                other.Cancel();
                both.Set();
                throw fault;
            }
            Check(both.WaitOne(10000));
            other.Token.ThrowIfCancellationRequested();
        }
        finally { Interlocked.Decrement(ref active); }
    });
    Check(false);
}
catch (AggregateException errors)
{
    Check(active == 0 && started == 2 && disposed == 2);
    var inner = errors.InnerExceptions;
    Check(inner.Count == 2 && (inner[0] == fault || inner[1] == fault));
    Check(inner[inner[0] == fault ? 1 : 0] is OperationCanceledException e && e.CancellationToken == other.Token);
}
Console.WriteLine("Foreign token and mixed faults passed");
