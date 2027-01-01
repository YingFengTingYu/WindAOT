using System.Threading;
using System.Threading.Tasks;
static void Check(string tag, Func<bool> action)
{
    try { Console.WriteLine(tag + ":" + action()); }
    catch (AggregateException ex) { Console.WriteLine(tag + ":AggregateException/" + ex.InnerExceptions.Count); }
    catch (ArgumentException ex) { Console.WriteLine(tag + ":" + ex.GetType().Name + "/" + ex.ParamName); }
    catch (OperationCanceledException ex) { Console.WriteLine(tag + ":OperationCanceledException/" + ex.CancellationToken.IsCancellationRequested); }
}
var done = Task.CompletedTask;
var pending = new TaskCompletionSource<int>();
Check("int-completed", () => Task.WaitAll(new[] {done}, 0));
Check("int-empty", () => Task.WaitAll(Array.Empty<Task>(), 0));
Check("int-pending", () => Task.WaitAll(new[] {pending.Task}, 0));
Check("int-finite", () => Task.WaitAll(new[] {pending.Task}, 10));
Check("int-invalid", () => Task.WaitAll(new[] {done}, -2));
Check("int-null", () => Task.WaitAll((Task[])null!, 0));
Check("int-null-element", () => Task.WaitAll(new Task[] {null!}, 0));
var fault = Task.FromException(new InvalidOperationException());
Check("int-fault-duplicate", () => Task.WaitAll(new[] {fault,fault}, 0));
Check("int-pending-fault", () => Task.WaitAll(new[] {fault,pending.Task}, 0));
using var cts = new CancellationTokenSource();
cts.Cancel();
Check("token-cancelled", () => { Task.WaitAll(new[] {done}, cts.Token); return true; });
Check("int-token-cancelled", () => Task.WaitAll(new[] {done}, 0, cts.Token));
Check("int-token-empty", () => Task.WaitAll(Array.Empty<Task>(), -1, default));
Check("int-token-pending", () => Task.WaitAll(new[] {pending.Task}, 10, default));
Check("timespan-pending", () => Task.WaitAll(new[] {pending.Task}, TimeSpan.Zero));
pending.SetResult(42);
Check("int-settled", () => Task.WaitAll(new[] {pending.Task}, -1));
Check("token-settled", () => { Task.WaitAll(new[] {pending.Task}, default(CancellationToken)); return true; });
Check("int-token-settled", () => Task.WaitAll(new[] {pending.Task}, 0, default));
Console.WriteLine("result:" + pending.Task.Result);
