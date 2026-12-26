using System.Runtime.CompilerServices;

namespace WindAOT.Managed;

// Keep a few idle workers for short, repeated operations (e.g. per-frame
// socket reads). Blocking work must never exhaust a fixed number of workers.
// The queue reserves one already waiting thread per item. If there is no
// unreserved waiter we start a thread, just as for a dedicated blocking call.
internal sealed class BackgroundWorker
{
    private static readonly Action?[] pending = new Action?[8];
    private static int head, count, idle;
    private Action? next;

    internal static void Submit(Action action)
    {
        lock (pending)
        {
            if (count < idle)
            {
                pending[(head + count) % pending.Length] = action;
                ++count;
                Monitor.Pulse(pending);
                return;
            }
        }
        var worker = new BackgroundWorker { next = action };
        new Thread(worker.Run) { IsBackground = true }.Start();
    }

    [MethodImpl(MethodImplOptions.InternalCall)]
    private static extern void ResetThread();

    private void Run()
    {
        do
        {
            Invoke();
            ResetThread();
        } while (Receive());
    }

    // Keep the delegate out of the stack frames that survive an idle wait.
    private void Invoke()
    {
        var action = next!;
        next = null;
        action();
    }

    private bool Receive()
    {
        lock (pending)
        {
            if (count == 0)
            {
                if (idle >= pending.Length) return false;
                ++idle;
                Monitor.Wait(pending, 5000);
                --idle;
                if (count == 0) return false;
            }
            next = pending[head];
            pending[head] = null;
            head = (head + 1) % pending.Length;
            --count;
            return true;
        }
    }
}
