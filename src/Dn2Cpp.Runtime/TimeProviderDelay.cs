using System;
using System.Threading;
using System.Threading.Tasks;

namespace Dn2Cpp.Runtime;

// CoreLib's DelayPromise derives from Task and reaches the CLR's TimerQueue.
// Supply only that boundary over the native task and managed ITimer contracts.
internal sealed class TimeProviderDelay
{
    private readonly TaskCompletionSource _completion = new();
    private ITimer? _timer;
    private CancellationTokenRegistration _registration;

    internal static Task Schedule(uint milliseconds, TimeProvider timeProvider, CancellationToken token)
    {
        if (token.IsCancellationRequested)
            return Task.FromCanceled(token);
        if (milliseconds == 0)
            return Task.CompletedTask;
        if (milliseconds == uint.MaxValue)
            return Task.Delay(Timeout.Infinite, token);
        TimeSpan due = TimeSpan.FromMilliseconds((long)milliseconds);
        if (timeProvider == TimeProvider.System)
            return Task.Delay(due, token);

        var promise = new TimeProviderDelay();
        // The public task must keep its timer alive even when the provider
        // keeps only weak references. Its AsyncState remains the user's view.
        DelayPromiseRuntime.SetOwner(promise._completion.Task, promise);
        ITimer timer;
        using (ExecutionContext.SuppressFlow())
            timer = timeProvider.CreateTimer(static state => ((TimeProviderDelay)state!).Fire(),
                promise, due, Timeout.InfiniteTimeSpan);
        var registration = token.UnsafeRegister(static (state, ct) => ((TimeProviderDelay)state!).Cancel(ct), promise);
        // Either callback can run inline, before its resource has been returned.
        lock (promise)
        {
            promise._timer = timer;
            promise._registration = registration;
        }
        if (promise._completion.Task.IsCompleted)
            promise.Cleanup();
        return promise._completion.Task;
    }

    private void Fire()
    {
        if (_completion.TrySetResult())
            Cleanup();
    }

    private void Cancel(CancellationToken token)
    {
        // Only cancellation must not run awaiting code on the thread calling Cancel.
        DelayPromiseRuntime.DeferContinuations(_completion.Task);
        if (_completion.TrySetCanceled(token))
            Cleanup();
    }

    private void Cleanup()
    {
        ITimer? timer;
        CancellationTokenRegistration registration;
        lock (this)
        {
            timer = _timer;
            if (timer is null)
                return;
            _timer = null;
            DelayPromiseRuntime.SetOwner(_completion.Task, null);
            registration = _registration;
            _registration = default;
        }
        registration.Dispose();
        timer.Dispose();
    }
}

internal static class DelayPromiseRuntime
{
    internal static void SetOwner(Task task, TimeProviderDelay? owner) =>
        throw new NotSupportedException("DelayPromiseRuntime.SetOwner is a WindAOT intrinsic.");

    internal static void DeferContinuations(Task task) =>
        throw new NotSupportedException("DelayPromiseRuntime.DeferContinuations is a WindAOT intrinsic.");
}
