using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
static IEnumerable<Task> YieldTasks(Task t) { yield return t; yield return t; }
static void Check(string tag, Action action) {
    try { action(); Console.WriteLine(tag + ":ok"); }
    catch (AggregateException ex) { Console.WriteLine(tag + ":" + ex.GetType().Name + "/" + ex.InnerExceptions.Count); }
    catch (ArgumentException ex) { Console.WriteLine(tag + ":" + ex.GetType().Name + "/" + ex.ParamName); }
    catch (OperationCanceledException ex) { Console.WriteLine(tag + ":" + ex.GetType().Name + "/" + ex.CancellationToken.IsCancellationRequested); }
}
var completed = Task.CompletedTask;
Check("array", () => Task.WaitAll((IEnumerable<Task>)new[] { completed }, default));
Check("list", () => Task.WaitAll((IEnumerable<Task>)new List<Task> { completed }, default));
Check("iterator", () => Task.WaitAll(YieldTasks(completed), default));
Check("empty", () => Task.WaitAll((IEnumerable<Task>)Array.Empty<Task>(), default));
Check("null", () => Task.WaitAll((IEnumerable<Task>)null!, default));
Check("null-element", () => Task.WaitAll((IEnumerable<Task>)new Task[] { null! }, default));
Check("fault", () => Task.WaitAll(YieldTasks(Task.FromException(new InvalidOperationException())), default));
using var cts = new CancellationTokenSource();
cts.Cancel();
Check("canceled", () => Task.WaitAll(YieldTasks(completed), cts.Token));
Check("canceled-empty", () => Task.WaitAll((IEnumerable<Task>)Array.Empty<Task>(), cts.Token));
using var pendingCts = new CancellationTokenSource();
var pending = new TaskCompletionSource<int>();
pendingCts.CancelAfter(20);
try { Task.WaitAll(YieldTasks(pending.Task), pendingCts.Token); Console.WriteLine("pending:unexpected"); }
catch (OperationCanceledException ex) { Console.WriteLine("pending:" + (ex.CancellationToken == pendingCts.Token) + "/" + !pending.Task.IsCompleted); }
pending.SetResult(42);
Console.WriteLine("settled:" + pending.Task.Result);
