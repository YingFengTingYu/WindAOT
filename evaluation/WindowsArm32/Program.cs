using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

internal static unsafe class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Record
    {
        public byte Tag;
        public long Value;
        public nint Address;
        public int Delta;
        public double Factor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Pair { public float X, Y; }

    [DllImport("WindArmProbe", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int wa_layout(Record* item, int size, int delta, int factor);
    [DllImport("WindArmProbe", CallingConvention = CallingConvention.StdCall, ExactSpelling = true)]
    private static extern double wa_mixed(int a, long b, double c, float d, int e, double f, int g);
    [DllImport("WindArmProbe", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern Pair wa_return_pair(Pair p, float f);
    [DllImport("WindArmProbe", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern long wa_invoke(delegate* unmanaged[Cdecl]<int, double, long, float, long> callback);
#if WIND_ARM_APP
    // The package may only resolve its own DLLs. Link this call against
    // WindowsApp.lib in the test DLL and exercise the same OS thread identity.
    [DllImport("WindArmProbe.dll", ExactSpelling = true, EntryPoint = "wa_thread_id")]
#else
    [DllImport("kernel32.dll", ExactSpelling = true)]
#endif
    private static extern uint GetCurrentThreadId();

    private const long A = 0x1234567887654321;
    private const long B = ~A;
    private static long shared;
    private static long counter;
    private static int done;
    private static int ready;
    private static int bad;
    [ThreadStatic] private static int marker;

    private static void Check(bool value, string what)
    {
        if (!value) throw new InvalidOperationException(what);
        Console.WriteLine("PASS " + what);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    private static long Callback(int a, double b, long c, float d) =>
        a == 71 && b == 11.25 && d == -2.5f ? c + a : 0;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Lane(Vector128<int> v) => v.GetElement(2) + v.GetElement(3);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Bits(ulong low, ulong high)
    {
        Check(BitOperations.LeadingZeroCount(low) == 59 && BitOperations.TrailingZeroCount(low) == 4 &&
              BitOperations.LeadingZeroCount(high) == 4 && BitOperations.TrailingZeroCount(high) == 59 &&
              BitOperations.PopCount(low | high) == 2, "64-bit bit scans");
        Check(Lane(Vector128.Create(7, 3, 9, 5)) == 14, "vector argument");
    }

    private static void Interop()
    {
        var r = new Record { Tag = 0x82, Value = -0x123456789L, Delta = -17, Factor = 2.25 };
        r.Address = (nint)(&r);
        int delta = (int)Marshal.OffsetOf<Record>(nameof(Record.Delta));
        int factor = (int)Marshal.OffsetOf<Record>(nameof(Record.Factor));
        Check(Unsafe.SizeOf<Record>() == Marshal.SizeOf<Record>() &&
              wa_layout(&r, sizeof(Record), delta, factor) == IntPtr.Size && r.Delta == 29, "native record");
        Check(wa_mixed(7, A, 2.5, 3.75f, -99, -5.25, 1234) == 1143, "mixed registers and stack");
        Pair p = wa_return_pair(new Pair { X = 3.5f, Y = 7.75f }, .25f);
        Check(p.X == 8 && p.Y == 3.25f, "homogeneous float pair");
        Check(wa_invoke(&Callback) == 0x10000004EL, "reverse P/Invoke");
    }

    private sealed class Node
    {
        public readonly Node? Prev;
        public readonly int Index;
        public Node(int i, Node? prev) { Index = i; Prev = prev; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ThrowAfterGc(Node last)
    {
        GC.Collect();
        if (last.Index == 511) throw new ApplicationException("after collection");
    }

    private static void Worker()
    {
        if (marker != 0 || GetCurrentThreadId() == 0) Interlocked.Increment(ref bad);
        marker = 42;
        Volatile.Write(ref ready, 1);
        for (int i = 0; i < 8192; ++i)
        {
            Volatile.Write(ref shared, (i & 1) == 0 ? A : B);
            Interlocked.Increment(ref counter);
        }
        Volatile.Write(ref done, 1);
    }

    private static void ThreadsAndGc()
    {
        marker = 17;
        uint id = GetCurrentThreadId();
        Volatile.Write(ref shared, A);
        var thread = new Thread(Worker);
        thread.Start();
        while (Volatile.Read(ref ready) == 0) Thread.Yield();
        do
        {
            long read = Volatile.Read(ref shared);
            if (read != A && read != B) Interlocked.Increment(ref bad);
        } while (Volatile.Read(ref done) == 0);
        thread.Join();
        Check(marker == 17 && id != 0 && id == GetCurrentThreadId() && bad == 0 &&
              Interlocked.Read(ref counter) == 8192 && Interlocked.CompareExchange(ref shared, A, B) == B &&
              Volatile.Read(ref shared) == A, "thread statics and 64-bit atomics");

        Node? chain = null;
        for (int i = 0; i < 512; ++i) chain = new Node(i, chain);
        int flow = 0;
        try { ThrowAfterGc(chain!); }
        catch (ApplicationException e) when (e.Message == "after collection") { flow = 1; }
        finally { flow += 2; }
        Check(flow == 3, "exception filter and finally");
        GC.Collect();
        int expected = 512;
        for (Node? node = chain; node != null; node = node.Prev)
            if (node.Index != --expected) throw new InvalidOperationException("broken link");
        Check(expected == 0, "GC roots and object links");
    }

    private static void Main(string[] args)
    {
        if (args.Length != 1) throw new ArgumentException("Specify the expected process RID.");
        var cpu = args[0] switch
        {
            "win-x86" => Architecture.X86, "win-x64" => Architecture.X64,
            "win-arm" => Architecture.Arm, "win-arm64" => Architecture.Arm64,
            _ => throw new ArgumentException("Unsupported Windows RID.")
        };
        int bytes = cpu is Architecture.X86 or Architecture.Arm ? 4 : 8;
        Check(OperatingSystem.IsWindows() && RuntimeInformation.ProcessArchitecture == cpu &&
              RuntimeInformation.RuntimeIdentifier == args[0] && BitConverter.IsLittleEndian &&
              IntPtr.Size == bytes && sizeof(CLong) == 4 && sizeof(CULong) == 4 && sizeof(NFloat) == bytes,
              "target identity and widths");
        Bits(16, 1UL << 59);
        Interop();
        ThreadsAndGc();
        Console.WriteLine("PASS Windows ABI " + args[0]);
    }
}
