static class Program
{
    private static readonly object Gate = new();
    private static readonly Lock CounterGate = new();
    private static readonly AutoResetEvent Ready = new(false);
    private static int counter, atomic, published;
    private static string? message;

    private static void Loop()
    {
        for (int i = 0; i < 300; i++)
        {
            lock (CounterGate) ++counter;
            Interlocked.Increment(ref atomic);
            if ((i & 63) == 1) GC.Collect();
        }
    }

    private static void Shutdown(bool fail)
    {
        var release = new ManualResetEvent(false);
        var sleeping = new AutoResetEvent(false);
        new Thread(() =>
        {
            sleeping.Set();
            Thread.Sleep(10000);
            Console.WriteLine("background kept process alive");
        }) { IsBackground = true }.Start();
        if (!sleeping.WaitOne(5000)) throw new TimeoutException();
        if (fail)
        {
            // Wake up blocked background workers at the same time as an
            // unhandled exception leaves Main.
            for (int i = 0; i < 8; ++i)
            {
                new Thread(() =>
                {
                    sleeping.Set();
                    release.WaitOne();
                    GC.Collect();
                }) { IsBackground = true }.Start();
                if (!sleeping.WaitOne(5000)) throw new TimeoutException();
            }
            release.Set();
            throw new InvalidOperationException("expected worker shutdown");
        }
        new Thread(() =>
        {
            Thread.Sleep(60);
            Console.WriteLine("foreground completed");
        }).Start();
    }

    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--leaf-poll") return LeafPolling.Run();
        if (args.Length != 0) Shutdown(true);
        // A beforefieldinit initializer may first run on the worker.
        int owner = Environment.CurrentManagedThreadId;
        System.Runtime.CompilerServices.RuntimeHelpers.EnsureSufficientExecutionStack();
        Console.WriteLine(System.Runtime.CompilerServices.RuntimeHelpers.TryEnsureSufficientExecutionStack());
        var t = new Thread(() =>
        {
            var text = new string('a', 19);
            lock (Gate)
            {
                Ready.Set();
                while (Volatile.Read(ref published) == 0)
                    if (!Monitor.Wait(Gate, 5000)) return;
                if (Thread.CurrentThread.ManagedThreadId != owner) message = text;
            }
            Loop();
        }) { IsBackground = true, Name = "worker" };
        t.Start();
        if (!Ready.WaitOne(5000)) return 1;
        lock (Gate)
        {
            GC.Collect();
            Volatile.Write(ref published, 1);
            Monitor.PulseAll(Gate);
        }
        Loop();
        if (!t.Join(5000)) return 2;
        Console.WriteLine(message);
        Console.WriteLine(Volatile.Read(ref counter));
        Console.WriteLine(Interlocked.Exchange(ref atomic, 0));
        Console.WriteLine(t.IsAlive);
        Ready.Dispose();
        Shutdown(false);
        return 0;
    }
}
