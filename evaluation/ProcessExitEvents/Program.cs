using System.Threading;

static class Program
{
    static string mode = "";
    static int calls;
    static int caller;

    static void Never(object? sender, EventArgs args) => Console.WriteLine("cancelled");
    static void Last(object? sender, EventArgs args) => Console.WriteLine("last");
    static void Next(object? sender, EventArgs args) => Console.WriteLine("late");

    static void First(object? sender, EventArgs args)
    {
        Console.WriteLine("first " + ++calls + " domain=" + ReferenceEquals(sender, AppDomain.CurrentDomain)
            + " empty=" + ReferenceEquals(args, EventArgs.Empty) + " code=" + Environment.ExitCode
            + " shutdown=" + Environment.HasShutdownStarted);
        if (mode == "thread-info" || mode == "worker-info")
            Console.WriteLine("caller=" + (Environment.CurrentManagedThreadId == caller)
                + " background=" + Thread.CurrentThread.IsBackground);
        AppDomain.CurrentDomain.ProcessExit -= Last;
        AppDomain.CurrentDomain.ProcessExit += Next;
        if (mode == "throw" || mode == "exit-throw") throw new InvalidOperationException("exit callback failed");
        if (mode == "change" || mode == "exit-change") Environment.ExitCode = 42;
        if (mode == "nested" && calls == 1) Environment.Exit(41);
    }

    static void Worker()
    {
        caller = Environment.CurrentManagedThreadId;
        Console.WriteLine("worker");
        Environment.Exit(23);
    }

    static int Main(string[] args)
    {
        mode = args.Length == 0 ? "default" : args[0];
        caller = Environment.CurrentManagedThreadId;
        var domain = AppDomain.CurrentDomain;
        domain.ProcessExit += Never;
        domain.ProcessExit += First;
        domain.ProcessExit -= Never;
        domain.ProcessExit += Last;
        domain.ProcessExit += Last;
        domain.ProcessExit -= Last;
        Console.WriteLine("main");
        if (mode == "default") return 0;
        Environment.ExitCode = 12;
        if (mode == "main-throw") throw new InvalidOperationException("main failed");
        if (mode == "worker" || mode == "worker-info")
        {
            var worker = new Thread(Worker) { IsBackground = true };
            worker.Start();
            worker.Join();
            Console.WriteLine("unexpected worker return");
        }
        if (mode == "exit" || mode == "exit-change" || mode == "exit-throw")
        {
            try { Environment.Exit(23); }
            catch (InvalidOperationException) { Console.WriteLine("caught"); }
            finally { Console.WriteLine("finally"); }
        }
        return 19;
    }
}
