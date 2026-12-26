using System.Threading.Channels;

var clock = new System.Diagnostics.Stopwatch();
Console.WriteLine(!clock.IsRunning && clock.ElapsedTicks == 0);
clock.Start();
clock.Start();
Thread.Sleep(4);
clock.Stop();
long paused = clock.ElapsedTicks;
var recorded = clock.Elapsed;
Thread.Sleep(4);
clock.Stop();
Console.WriteLine(!clock.IsRunning && paused > 0 && clock.ElapsedTicks == paused && recorded == clock.Elapsed);
Console.WriteLine(clock.ElapsedMilliseconds == (long)recorded.TotalMilliseconds);
clock.Start();
Thread.Sleep(4);
clock.Stop();
Console.WriteLine(clock.ElapsedTicks > paused);
clock.Restart();
Console.WriteLine(clock.IsRunning);
clock.Reset();
Console.WriteLine(!clock.IsRunning && clock.ElapsedTicks == 0);
var started = System.Diagnostics.Stopwatch.StartNew();
Console.WriteLine(started.IsRunning);

using (var stop = new CancellationTokenSource())
{
    Console.WriteLine(Task.Delay(TimeSpan.Zero, stop.Token).IsCompletedSuccessfully);
    Task.Delay(TimeSpan.FromMilliseconds(3)).GetAwaiter().GetResult();
    Task.Delay(2, stop.Token).GetAwaiter().GetResult();
    var waiting = Task.Delay(Timeout.Infinite, stop.Token);
    var finite = Task.Delay(TimeSpan.FromDays(32), stop.Token);
    Console.WriteLine(!waiting.IsCompleted && !finite.IsCompleted);
    stop.Cancel();
    var zero = Task.Delay(0, stop.Token);
    Console.WriteLine(waiting.IsCanceled && finite.IsCanceled && zero.IsCanceled);
    try { finite.GetAwaiter().GetResult(); }
    catch (TaskCanceledException ex) { Console.WriteLine(ex.CancellationToken.IsCancellationRequested); }
    try { Task.Delay(-2, stop.Token).Wait(); }
    catch (ArgumentOutOfRangeException) { Console.WriteLine("bad delay"); }
}
using (var stop = new CancellationTokenSource(10))
{
    try { Task.Delay(TimeSpan.FromSeconds(30), stop.Token).GetAwaiter().GetResult(); }
    catch (OperationCanceledException ex) { Console.WriteLine(ex.CancellationToken.IsCancellationRequested); }
}

// Run more nested blocking continuations than the native idle cache can
// hold. A fixed pool without a fallback for blocking work would deadlock.
Console.WriteLine(Nested(12).GetAwaiter().GetResult());
static Task<int> Nested(int depth) => Task.Run(() =>
    depth == 0 ? 1 : Nested(depth - 1).GetAwaiter().GetResult() + 1);

int total = 0;
for (int i = 1; i <= 40; i++)
{
    int sample = i;
    total += Task.Run(() => sample).GetAwaiter().GetResult();
}
Console.WriteLine(total);

var timed = new TaskCompletionSource<int>();
Console.WriteLine(timed.Task.Wait(0));
Console.WriteLine(timed.Task.Wait(TimeSpan.FromMilliseconds(8)));
try { timed.Task.Wait(-2); }
catch (ArgumentOutOfRangeException) { Console.WriteLine("bad wait"); }
var complete = Task.Run(() => { Thread.Sleep(10); timed.SetResult(7); });
Console.WriteLine(timed.Task.Wait(10000));
Console.WriteLine(timed.Task.Wait(0));
Console.WriteLine(timed.Task.Result);
complete.Wait();
try { Task.FromException<int>(new InvalidOperationException()).Wait(0); }
catch (AggregateException e) { Console.WriteLine(e.InnerExceptions[0] is InvalidOperationException); }
var canceled = new TaskCompletionSource<int>();
canceled.TrySetCanceled();
try { canceled.Task.Wait(-1); }
catch (AggregateException e) { Console.WriteLine(e.InnerExceptions[0] is TaskCanceledException); }

var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
var work = Transform(pending.Task);
Console.WriteLine(work.IsCompleted);
Console.WriteLine(pending.TrySetResult(12));
Console.WriteLine(work.GetAwaiter().GetResult());
Console.WriteLine(pending.TrySetResult(32));
Console.WriteLine(Faulted().GetAwaiter().GetResult());
Console.WriteLine(Task.Run(() => 123).Result);
var channel = Channel.CreateBounded<int>(1);
var read = Read(channel.Reader);
Console.WriteLine(channel.Writer.TryWrite(6));
Console.WriteLine(read.GetAwaiter().GetResult());
Console.WriteLine(channel.Writer.TryComplete());
using var cancel = new CancellationTokenSource();
int calls = 0;
using var registration = cancel.Token.Register(() => calls++);
cancel.Cancel();
Console.WriteLine(calls);
Console.WriteLine(cancel.Token.IsCancellationRequested);
using var signal = new AutoResetEvent(false);
using var timer = new Timer(_ => signal.Set());
timer.Change(10,-1);
Console.WriteLine(signal.WaitOne(5000));

static async Task<int> Transform(Task<int> input)
{
    int value = await input;
    await Task.Delay(1).ConfigureAwait(false);
    return value + await Task.FromResult(4);
}
static async Task<bool> Faulted()
{
    try { await Task.FromException<int>(new ArgumentException("failure")); }
    catch (ArgumentException e) { return e.Message == "failure"; }
    return false;
}
static async Task<int> Read(ChannelReader<int> source)
{
    if (await source.WaitToReadAsync().ConfigureAwait(false) && source.TryRead(out int value)) return value;
    return -1;
}
