using System.Collections;
using System.Runtime.InteropServices;

sealed class Proxy(int id)
{
    public int Id { get; } = id;
}

sealed unsafe class Wrappers : ComWrappers
{
    public int Count;
    protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
    {
        count = 0;
        return null;
    }

    protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) =>
        new Proxy(Interlocked.Increment(ref Count));
    protected override void ReleaseObjects(IEnumerable objects) { }
}

static class Program
{
    private static readonly Wrappers Factory = new();
    private static WeakReference<Proxy>? reference;
    private static WeakReference? plain;

#if WINDOWS_APP
    [DllImport("__Internal", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
#else
    [DllImport("ComWeakProbe.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
#endif
    private static extern nint weak_probe(int operation);

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static Proxy Import() =>
        (Proxy)Factory.GetOrCreateObjectForComInstance(weak_probe(0), CreateObjectFlags.TrackerObject);

    private static void Create()
    {
        var first = Import();
        reference = new WeakReference<Proxy>(first);
        plain = new WeakReference(null);
        plain.Target = first;
        Check(reference.TryGetTarget(out var target) && ReferenceEquals(target, first), "Initial target");
        Check(ReferenceEquals(plain.Target, first) && first.Id == 1, "Initial identity");
    }

    private static void Recover()
    {
        Check(reference!.TryGetTarget(out var next) && next.Id == 2, "RCW was not rehydrated");
        Check(ReferenceEquals(next, plain!.Target) && ReferenceEquals(next, Import()), "Lost identity");
        Check(Factory.Count == 2 && weak_probe(2) == 0, "Wrong owner lifetime");
        weak_probe(1);
        GC.KeepAlive(next);
    }

    // Discard each stack before collection, including conservative roots.
    private static void Run(ThreadStart action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                Check(weak_probe(3) >= 0, "MTA initialization failed");
                try { action(); }
                finally { weak_probe(4); }
            }
            catch (Exception e) { error = e; }
        });
        thread.Start();
        thread.Join();
        if (error != null) throw error;
        for (int i = 0; i < 4; ++i)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
    }

    static void Main()
    {
        ComWrappers.RegisterForTrackerSupport(Factory);
        Run(Create);
        Run(Recover);
        Check(weak_probe(2) == 1, "Native owner leaked");
        Check(!reference!.TryGetTarget(out _) && plain!.Target == null, "Recreated dead native owner");
        Check(Factory.Count == 2, "Unexpected proxy");
        Console.WriteLine("COM weak reference rehydration, identity and expiration passed");
    }
}
