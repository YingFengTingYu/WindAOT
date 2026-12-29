using System.Runtime.InteropServices;

static class Program
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int Probe();

    [DllImport("ThreadProbe", EntryPoint = "thread_probe", ExactSpelling = true,
        CallingConvention = CallingConvention.Cdecl)]
    private static extern int Invoke(Probe callback, int separate);

    private static Thread? observed;

    static int Capture()
    {
        var current = Thread.CurrentThread;
        observed = current;
        GC.Collect();
        if (!ReferenceEquals(current, Thread.CurrentThread)) throw new InvalidOperationException();
        return (current.IsThreadPoolThread ? 1 : 0) | (current.IsBackground ? 2 : 0);
    }

    static int Check(bool separate)
    {
        Probe callback = Capture;
        int flags = Invoke(callback, separate ? 1 : 0);
        GC.KeepAlive(callback);
        return flags;
    }

    static void CheckStopped()
    {
        GC.Collect();
        var current = observed!;
        Console.WriteLine(current.IsAlive);
        try { Console.WriteLine(current.IsThreadPoolThread); }
        catch (ThreadStateException) { Console.WriteLine("stopped pool query"); }
        try { Console.WriteLine(current.IsBackground); }
        catch (ThreadStateException) { Console.WriteLine("stopped background query"); }
        try { current.IsBackground = true; }
        catch (ThreadStateException) { Console.WriteLine("stopped background change"); }
    }

    static void Main(string[] args)
    {
        if (args is ["--empty"])
        {
            NativePromises.CheckEmptyWait();
            return;
        }
        NativePromises.Run();
        if (args is ["--promises"]) return;
        Console.WriteLine(Check(false));
        Console.WriteLine(Check(true));
        CheckStopped();
        Console.WriteLine(Task.Run(() => Check(false)).GetAwaiter().GetResult());
        Console.WriteLine(Task.Run(() => Check(true)).GetAwaiter().GetResult());
        CheckStopped();
        Console.WriteLine(Capture());
    }
}
