using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Dn2Cpp.Evaluation;

internal static partial class Program
{
    private sealed class Signal : TaskCompletionSource
    {
        internal int Counter;
        internal Signal() : base(TaskCreationOptions.RunContinuationsAsynchronously) => Counter = 731;
    }

    [DllImport("kernel32.dll")]
    private static extern nint GetCurrentThread();
    [DllImport("kernel32.dll")]
    private static extern int GetThreadPriority(nint thread);
    [DllImport("ole32.dll")]
    private static extern int CoGetApartmentType(out int kind, out int qualifier);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Power(int value) => int.IsPow2(value);

    private static void Main(string[] args)
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.MTA)
            throw new Exception("The default entry apartment must be MTA.");
        using (var first = new ManualResetEvent(true))
        using (var second = new AutoResetEvent(true))
            if (!WaitHandle.WaitAll([first, second], 0))
                throw new Exception("A normal MTA wait failed.");
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        if (args is ["exit"])
        {
            Environment.ExitCode = 23;
            Console.WriteLine(Environment.ExitCode);
            return;
        }
        if (args is ["pressure"])
        {
            int before = GC.CollectionCount(0);
            GC.AddMemoryPressure(8 * 1024 * 1024);
            int first = GC.CollectionCount(0);
            GC.RemoveMemoryPressure(8 * 1024 * 1024);
            Console.WriteLine(first > before);
            Console.WriteLine(GC.CollectionCount(0) == first);
            return;
        }
        try { GC.AddMemoryPressure(0); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("bad add"); }
        try { GC.RemoveMemoryPressure(-1); }
        catch (ArgumentOutOfRangeException) { Console.WriteLine("bad remove"); }
        foreach (int n in new[] { int.MinValue, -1, 0, 1, 2, 3, 4, 1025, 1 << 30 })
            Console.WriteLine(Power(n));
        var source = new Signal();
        Console.WriteLine(source.Task.Wait(0));
        source.SetResult();
        Console.WriteLine(source.Task.Wait(-1));
        Console.WriteLine(source.Counter);
        Console.WriteLine(Task.CompletedTask.Wait(int.MaxValue));
        try { Task.CompletedTask.Wait(-2); }
        catch (ArgumentOutOfRangeException e) { Console.WriteLine(e.ParamName); }
        try { Task.FromException(new ArgumentException()).Wait(1000); }
        catch (AggregateException e) { Console.WriteLine(e.InnerException is ArgumentException); }
        var error = new Exception("with data");
        error.Data["reason"] = 1234;
        GC.Collect();
        Console.WriteLine((int)error.Data["reason"]!);
        Console.WriteLine(new Exception().Data.Count);
        var worker = new Thread(() =>
        {
            Console.WriteLine(GetThreadPriority(GetCurrentThread()));
            Console.WriteLine(Thread.CurrentThread.GetApartmentState() == ApartmentState.STA);
            Console.WriteLine(CoGetApartmentType(out int mode, out _) == 0 && (mode == 0 || mode == 3));
        });
        Console.WriteLine(worker.GetApartmentState() == ApartmentState.Unknown);
        worker.SetApartmentState(ApartmentState.STA);
        worker.Priority = ThreadPriority.AboveNormal;
        Console.WriteLine(worker.Priority == ThreadPriority.AboveNormal);
        worker.Start();
        worker.Join();
        Console.WriteLine("runtime end");
    }
}
