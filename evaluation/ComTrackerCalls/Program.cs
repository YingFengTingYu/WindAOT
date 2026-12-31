using System.Collections;
using System.Runtime.InteropServices;

sealed unsafe class Wrappers : ComWrappers
{
    protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
    {
        count = 0;
        return null; // Exercise only CoreLib's built-in interfaces.
    }

    protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) =>
        throw new NotSupportedException();
    protected override void ReleaseObjects(IEnumerable objects) => throw new NotSupportedException();
}

static unsafe class Program
{
    private static readonly Wrappers Wrappers = new();
    private static readonly Guid IUnknown = new("00000000-0000-0000-c000-000000000046");
    private static readonly Guid Tracker = new("64bd43f8-bfee-4ec4-b7eb-2935158dae21");
    private static WeakReference? weak;
    private static nint identity, tracker;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static nint Query(nint p, Guid iid)
    {
        Check(Marshal.QueryInterface(p, in iid, out nint result) == 0 && result != 0, "QueryInterface");
        return result;
    }

    private static uint TrackerCount(int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, uint>)(*(nint**)tracker)[slot])(tracker);

    private static int Peg(int slot) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)tracker)[slot])(tracker);

    // Leave the tracker as the only native owner, then let the thread and
    // all conservative stack roots disappear before the collection.
    private static void Export()
    {
        var value = new object();
        weak = new WeakReference(value);
        identity = Wrappers.GetOrCreateComInterfaceForObject(value, CreateComInterfaceFlags.TrackerSupport);
        tracker = Query(identity, Tracker);
        Check(TrackerCount(3) == 1 && TrackerCount(3) == 2, "Tracker AddRef");
        Check(Peg(5) == 0 && Peg(5) == 0, "Peg");
        Check(Marshal.Release(tracker) == 1 && Marshal.Release(identity) == 0, "Independent COM release");
        Check(TrackerCount(4) == 1, "Independent tracker release");
    }

    private static void CheckTracker()
    {
        object value = weak!.Target ?? throw new Exception("Lost tracker root");
        Check(ComWrappers.TryGetObject(tracker, out object? actual) && ReferenceEquals(value, actual),
            "Tracker dispatch");
        nint p = Query(tracker, IUnknown);
        Check(p == identity && Marshal.Release(p) == 0, "QI from tracker-only owner");
        Check(Peg(6) == 0 && Peg(6) == 0, "Unpeg");
    }

    private static void DropTracker()
    {
        object value = weak!.Target ?? throw new Exception("Lost globally pegged target");
        nint p = Wrappers.GetOrCreateComInterfaceForObject(value, CreateComInterfaceFlags.TrackerSupport);
        Check(p == identity && TrackerCount(4) == 0, "Managed re-export");
        Check(Marshal.AddRef(p) == 2 && Marshal.Release(p) == 1 && Marshal.Release(p) == 0,
            "COM release after tracker release");
        p = Wrappers.GetOrCreateComInterfaceForObject(value, CreateComInterfaceFlags.TrackerSupport);
        Check(p == identity && TrackerCount(3) == 1 && Marshal.Release(p) == 0, "Dormant CCW reuse");
        Check(TrackerCount(4) == 0, "Final tracker release");
        identity = tracker = 0;
    }

    private static void RunAndCollect(ThreadStart action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception e) { error = e; }
        });
        thread.Start();
        thread.Join();
        if (error != null) throw error;
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    static void Main(string[] args)
    {
        nint plain = Wrappers.GetOrCreateComInterfaceForObject(new object(), CreateComInterfaceFlags.None);
        Check(Marshal.QueryInterface(plain, in Tracker, out nint result) == unchecked((int)0x80004002)
            && result == 0 && Marshal.Release(plain) == 0, "Plain wrapper exposed a tracker");
        if (args.Length == 1 && args[0] == "--unsupported")
        {
            try { Wrappers.GetOrCreateComInterfaceForObject(new object(), CreateComInterfaceFlags.TrackerSupport); }
            catch (PlatformNotSupportedException)
            {
                Console.WriteLine("COM tracker rejected on unsupported target");
                return;
            }
            throw new Exception("Unexpected tracker support");
        }
        RunAndCollect(Export);
        RunAndCollect(CheckTracker);
        RunAndCollect(DropTracker);
        Check(!weak!.IsAlive, "Released tracker kept the target alive");
        GC.KeepAlive(Wrappers);
        Console.WriteLine("COM tracker ABI, identity and lifetime passed");
    }
}
