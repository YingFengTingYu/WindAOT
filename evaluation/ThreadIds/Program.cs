using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read() => Environment.CurrentManagedThreadId;

    static int Sample()
    {
        int id = Read();
        if (id <= 0 || id != Thread.CurrentThread.ManagedThreadId || Read() != id)
            throw new Exception("current thread mismatch");
        return id;
    }

    static void Main()
    {
        int main = Sample();
        int worker = 0;
        using var release = new ManualResetEvent(false);
        var thread = new Thread(() =>
        {
            worker = Sample();
            release.WaitOne();
        });
        int expected = thread.ManagedThreadId;
        if (thread.ThreadState != ThreadState.Unstarted || thread.IsAlive)
            throw new Exception("unstarted thread state");
        thread.Start();
        try
        {
            var state = thread.ThreadState;
            if (!thread.IsAlive || (state != ThreadState.Running && state != ThreadState.WaitSleepJoin))
                throw new Exception("Start returned before the thread started");
        }
        finally { release.Set(); }
        if (!thread.Join(10000) || thread.ThreadState != ThreadState.Stopped || thread.IsAlive ||
            worker == main || worker != expected || worker != thread.ManagedThreadId || main != Sample())
            throw new Exception("worker identity");
        Console.WriteLine("Thread IDs match and remain stable");

        var getter = typeof(Environment).GetProperty(nameof(Environment.CurrentManagedThreadId))!.GetMethod!;
        if ((int)getter.Invoke(null, null)! != main || getter.CreateDelegate<Func<int>>()() != main)
            throw new Exception("indirect identity");
        Console.WriteLine("Reflected and delegated IDs match");
    }
}
