using System.Collections;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

class Payload(int value)
{
    public int Value { get; } = value;
}

sealed unsafe class ManualWrappers : ComWrappers
{
    // Entry seven crosses a dispatch block on both pointer widths.
    public const int Count = 8;
    private static readonly ComInterfaceEntry* Entries = MakeEntries();

    public static Guid InterfaceId(int index) => new Guid(0x3f412e10 + index, 0x1bc3, 0x4814,
        0x84, 0x21, 0x71, 0x4f, 0x57, 0x17, 0xe8, 0x21);

    public static nint Table => Entries[0].Vtable;

    private static ComInterfaceEntry* MakeEntries()
    {
        GetIUnknownImpl(out nint query, out nint addRef, out nint release);
        if (query == 0 || addRef == 0 || release == 0) throw new Exception("Missing IUnknown callbacks");
        // The runtime owns these tables for the lifetime of ManualWrappers.
        var entries = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(
            typeof(ManualWrappers), Count * sizeof(ComInterfaceEntry) + 4 * sizeof(nint));
        var table = (nint*)(entries + Count);
        table[0] = query;
        table[1] = addRef;
        table[2] = release;
        table[3] = (nint)(delegate* unmanaged[Stdcall]<ComInterfaceDispatch*, int>)&Read;
        for (int i = 0; i < Count; i++)
            entries[i] = new ComInterfaceEntry { IID = InterfaceId(i), Vtable = (nint)table };
        return entries;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int Read(ComInterfaceDispatch* self)
    {
        try { return ComInterfaceDispatch.GetInstance<Payload>(self).Value; }
        catch { return -1; }
    }

    protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
    {
        if (obj is not Payload || flags != CreateComInterfaceFlags.None) throw new NotSupportedException();
        count = Count;
        return Entries;
    }

    protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) =>
        throw new NotSupportedException();
    protected override void ReleaseObjects(IEnumerable objects) => throw new NotSupportedException();
}

sealed class NativeValue : Payload, ICustomQueryInterface
{
    public NativeValue() : base(135) { }
    public nint Identity;
    public int Visits;
    public int Failures;

    public CustomQueryInterfaceResult GetInterface(ref Guid iid, out nint result)
    {
        result = 0;
        if (iid == ManualWrappers.InterfaceId(5))
        {
            Failures++;
            throw new InvalidOperationException("Use the static interface map");
        }
        if (iid != ManualWrappers.InterfaceId(7))
            return CustomQueryInterfaceResult.NotHandled;
        GC.Collect();
        Visits++;
        Guid actual = ManualWrappers.InterfaceId(6);
        return Marshal.QueryInterface(Identity, in actual, out result) == 0
            ? CustomQueryInterfaceResult.Handled : CustomQueryInterfaceResult.Failed;
    }
}

static unsafe class Program
{
    private static readonly ManualWrappers Wrappers = new();
    private static readonly Guid IUnknown = new("00000000-0000-0000-c000-000000000046");
    private static nint owned;
    private static WeakReference? weak;
    private static Exception? error;

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    private static nint Acquire(Payload value)
    {
        nint pointer = Wrappers.GetOrCreateComInterfaceForObject(value, CreateComInterfaceFlags.None);
        Check(pointer != 0, "No IUnknown");
        return pointer;
    }

    private static nint Query(nint self, Guid iid)
    {
        int hr = Marshal.QueryInterface(self, in iid, out nint result);
        Check(hr == 0 && result != 0, "Interface query failed");
        return result;
    }

    private static void CheckEntry(nint identity, int index, Payload value)
    {
        nint ptr = Query(identity, ManualWrappers.InterfaceId(index));
        try
        {
            nint roundTrip = Query(ptr, IUnknown);
            try { Check(roundTrip == identity, "Inconsistent IUnknown identity"); }
            finally { Marshal.Release(roundTrip); }
            Check(ComWrappers.TryGetObject(ptr, out var target) && ReferenceEquals(target, value),
                "Managed identity lost");
            var table = *(nint**)ptr;
            Check((nint)table == ManualWrappers.Table && table[3] != 0, "Unexpected vtable");
            var read = (delegate* unmanaged[Stdcall]<ComWrappers.ComInterfaceDispatch*, int>)table[3];
            Check(read((ComWrappers.ComInterfaceDispatch*)ptr) == value.Value, "Incorrect dispatch");
        }
        finally { Marshal.Release(ptr); }
    }

    private static void CheckIdentity()
    {
        var value = new Payload(63);
        nint p = Acquire(value);
        try
        {
            nint second = Acquire(value);
            try
            {
                Check(second == p, "Duplicate wrapper");
                int count = Marshal.AddRef(second);
                int after = Marshal.Release(second);
                Check(count == 3 && after == 2, "Unbalanced native reference count");
            }
            finally { Marshal.Release(second); }
            for (int i = 0; i < ManualWrappers.Count; i++) CheckEntry(p, i, value);
            Guid absent = ManualWrappers.InterfaceId(100);
            int hr = Marshal.QueryInterface(p, in absent, out nint missing);
            if (hr == 0 && missing != 0) Marshal.Release(missing);
            Check(hr == unchecked((int)0x80004002) && missing == 0, "Unknown IID accepted");
        }
        finally { Check(Marshal.Release(p) == 0, "Initial release"); }

        Collect();
        p = Acquire(value);
        try { CheckEntry(p, ManualWrappers.Count - 1, value); }
        finally { Check(Marshal.Release(p) == 0, "Repeated release"); }
        GC.KeepAlive(value);
    }

    private static void OnNewThread(ThreadStart action)
    {
        error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.Start();
        thread.Join();
        if (error is not null) throw error;
    }

    private static void Collect()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    // Terminate every thread that has seen a strong managed reference before
    // testing for collection. A conservative collector can retain old stack slots.
    private static void CheckLifetime()
    {
        try
        {
            OnNewThread(() =>
            {
                var value = new Payload(97);
                weak = new WeakReference(value);
                owned = Acquire(value);
            });
            Collect();
            OnNewThread(() =>
            {
                var value = weak!.Target as Payload ?? throw new Exception("Unrooted active wrapper");
                CheckEntry(owned, 7, value);
                nint p = owned;
                owned = 0;
                Check(Marshal.Release(p) == 0, "Final release");
            });
            for (int i = 0; i < 3; i++) Collect();
            OnNewThread(() => Check(!weak!.IsAlive, "Wrapper kept a released object alive"));
        }
        finally
        {
            if (owned != 0) Marshal.Release(owned);
            GC.KeepAlive(Wrappers);
        }
    }

    [DllImport("ComThreadProbe.dll", CallingConvention = CallingConvention.Cdecl,
        EntryPoint = "run_query", ExactSpelling = true)]
    private static extern int Invoke(nint identity, Guid* iid, nint expectedTable);

    private static void CheckUnmanagedCaller()
    {
        var value = new NativeValue();
        nint identity = Acquire(value);
        try
        {
            value.Identity = identity;
            var iid = ManualWrappers.InterfaceId(7);
            Check(Invoke(identity, &iid, ManualWrappers.Table) == value.Value, "Unmanaged caller");
            Check(value.Visits == 1, "Custom interface not reached");
            CheckEntry(identity, 5, value);
            Check(value.Failures == 1, "Static fallback was not exercised");
        }
        finally
        {
            value.Identity = 0;
            Check(Marshal.Release(identity) == 0, "Foreign caller release");
        }
        GC.KeepAlive(value);
    }

    static void Main(string[] args)
    {
        if (args.Length != 0)
        {
            Check(args.Length == 1 && args[0] == "--foreign", "Unexpected mode");
            CheckUnmanagedCaller();
            Console.WriteLine("Foreign COM query and callback passed");
            return;
        }
        CheckIdentity();
        CheckLifetime();
        Console.WriteLine("COM identity, dispatch and lifetime passed");
    }
}
