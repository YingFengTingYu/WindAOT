using System.Runtime.ExceptionServices;

internal static class Program
{
    private static readonly Exception Marker = new InvalidOperationException("marker");
    private static string _trace = "";

    private static void First(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (e.Exception != Marker) return;
        _trace += "A";
        // An observer failure must neither replace the original exception
        // nor suppress the next handler in the invocation list.
        throw new ApplicationException("observer");
    }

    private static void Second(object? sender, FirstChanceExceptionEventArgs e)
    {
        if (e.Exception == Marker) _trace += "B";
    }

    private static bool Filter(Exception e)
    {
        if (e != Marker || _trace != "AB") return false;
        _trace += "F";
        return true;
    }

    private static void ThrowMarker() => throw Marker;

    private static void Main(string[] args)
    {
        var domain = AppDomain.CurrentDomain;
        domain.FirstChanceException += First;
        domain.FirstChanceException += Second;
        try
        {
            try { ThrowMarker(); }
            catch (Exception e) when (Filter(e)) { throw; }
        }
        catch (Exception e) when (e == Marker) { _trace += "C"; }
        domain.FirstChanceException -= First;
        try { ThrowMarker(); }
        catch (Exception e) when (e == Marker) { _trace += "C"; }
        domain.FirstChanceException -= Second;
        try { ThrowMarker(); }
        catch (Exception e) when (e == Marker) { _trace += "C"; }
        Console.WriteLine(_trace);
        if (_trace != "ABFABCBCC") throw new Exception("Dispatch order");

        UnhandledExceptionEventHandler removed = (_, _) => Console.WriteLine("Removed");
        domain.UnhandledException += removed;
        domain.UnhandledException -= removed;
        domain.UnhandledException += (_, _) => throw new ApplicationException("observer");
        domain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject == Marker && e.IsTerminating)
                Console.WriteLine("Terminating with marker");
        };
        if (args.Length == 0) return;
        if (args[0] == "main") ThrowMarker();
        if (args[0] == "worker")
        {
            new Thread(ThrowMarker).Start();
            Thread.Sleep(10000);
            throw new Exception("Worker failure did not terminate the process");
        }
    }
}
