using System;
using System.Threading;

namespace Dn2Cpp.Runtime;

internal static class CancellationTimers
{
    // CoreLib's two-argument constructor has validated delay and timeProvider.
    // Only the source's timer slot differs from the managed layout. Keep the
    // virtual provider call, ExecutionContext scope and ITimer dispatch in IL.
    internal static void Initialize(CancellationTokenSource source, TimeSpan delay, TimeProvider timeProvider)
    {
        if (delay == TimeSpan.Zero)
        {
            source.Cancel();
            return;
        }
        if (ReferenceEquals(timeProvider, TimeProvider.System))
        {
            source.CancelAfter(delay);
            return;
        }

        using (ExecutionContext.SuppressFlow())
        {
            ITimer timer = timeProvider.CreateTimer(TimerCallback, source, delay, Timeout.InfiniteTimeSpan);
            if (timer != null)
                CancellationRuntime.Attach(source,
                    ms => timer.Change(ms == -1 ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds((double)ms),
                        Timeout.InfiniteTimeSpan),
                    () => timer.Dispose());
        }
    }

    private static void TimerCallback(object? state) => CancellationRuntime.Notify((CancellationTokenSource)state!);
}

internal static class CancellationRuntime
{
    internal static void Attach(CancellationTokenSource source, Action<long> change, Action dispose) =>
        throw new NotSupportedException("CancellationRuntime.Attach requires the native source layout.");

    internal static void Notify(CancellationTokenSource source) =>
        throw new NotSupportedException("CancellationRuntime.Notify requires the native source layout.");
}
