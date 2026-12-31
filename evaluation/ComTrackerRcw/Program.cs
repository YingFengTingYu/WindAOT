using System.Collections;
using System.Runtime.InteropServices;

sealed unsafe class Wrappers : ComWrappers
{
    public int Released;

    protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
    {
        count = 0;
        return null;
    }

    protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) => new object();
    protected override void ReleaseObjects(IEnumerable objects)
    {
        foreach (object _ in objects) Released++;
    }
}

static class Program
{
    private static readonly Wrappers Wrappers = new();
    private static object? first, second;
    private static Exception? failure;

#if WINDOWS_APP
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
#else
    [DllImport("ComTrackerProbe.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
#endif
    private static extern nint tracker_probe(int operation);

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    private static object Import() =>
        Wrappers.GetOrCreateObjectForComInstance(tracker_probe(0), CreateObjectFlags.TrackerObject);

    private static Thread Start(ThreadStart action)
    {
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { failure = e; }
        });
        thread.Start();
        return thread;
    }

    private static void CheckRace()
    {
        var left = Start(() => first = Import());
        var right = Start(() => second = Import());
        left.Join();
        right.Join();
        if (failure != null) throw failure;
        Check(first != null && ReferenceEquals(first, second), "Lost RCW identity");
        Check(tracker_probe(1) == 1, "Manager was not registered exactly once");
        Check(tracker_probe(2) == 2, "Lost race leaked a tracker source");
        Check(tracker_probe(3) == 0, "Race loser disconnected the winning RCW");
        first = second = null;
    }

    private static void CheckContext()
    {
        Check(tracker_probe(6) >= 0, "Initialize MTA");
        try
        {
            var value = Import();
            Check(tracker_probe(2) == 2, "New wrapper did not connect");
            Check(tracker_probe(8) == 0, "Cross-apartment notification failed");
            Check(Wrappers.Released == 0 && tracker_probe(2) == 2, "Foreign STA detached an MTA wrapper");
            Check(tracker_probe(4) == 0 && Wrappers.Released == 1, "Context cleanup");
            Check(tracker_probe(2) == 0, "Context left a tracker source live");
            GC.KeepAlive(value);
        }
        finally { tracker_probe(7); }
    }

    private static void Run(ThreadStart test)
    {
        Start(test).Join();
        if (failure != null) throw failure;
        for (int i = 0; i < 4; ++i)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Check(tracker_probe(2) == 0 && tracker_probe(5) == 1, "Unbalanced COM or tracker references");
        Check(tracker_probe(3) == 1, "Incorrect finalizer disconnect count");
    }

    static void Main()
    {
        ComWrappers.RegisterForTrackerSupport(Wrappers);
        Run(CheckRace);
        Run(CheckContext);
        Console.WriteLine("COM tracker manager, RCW identity, finalizer and thread teardown passed");
    }
}
