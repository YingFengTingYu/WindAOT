using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static unsafe class Program
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate nint Peer(nint env, nint self, nint value);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate long Mixed(nint env, nint self, int code, long value, float scale, double bias);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate double Floating(double x, float y, int z);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate void Sink(nint env, nint self, nint data);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate uint Start(nint state);

    private delegate int Generic<T>(T input);
    private delegate void Unsupported(Span<int> values);

    private sealed class Receiver(int offset)
    {
        public nint Invoke(nint env, nint self, nint value) => (env ^ self) + value + offset;
    }

    private static readonly Delegate[] Cache =
    [
        new Peer(new Receiver(7).Invoke),
        new Peer(new Receiver(31).Invoke),
        new Mixed(Mix),
        new Floating(Scale),
        new Sink(Store),
        new Start(ThreadProc)
    ];

    private static nint _stored;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Delegate Load(int index) => Cache[index];

    // Keep exactly one non-generic GetFunctionPointerForDelegate call site
    // shared by every delegate shape, including the exception probes.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static nint Address(Delegate callback) => Marshal.GetFunctionPointerForDelegate(callback);

    private static long Mix(nint env, nint self, int code, long value, float scale, double bias) =>
        value + (long)env - (long)self + code + (long)(scale * bias);
    private static double Scale(double x, float y, int z) => x + y * z;
    private static void Store(nint env, nint self, nint data) => _stored = env + self + data;
    private static uint ThreadProc(nint state) => (uint)((state * 3) + 7);
    private static int Identity(int value) => value;
    private static void SpanBody(Span<int> values) => values.Clear();

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint CreateThread(nint security, nuint stack, nint start, nint state, uint flags, nint id);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern uint WaitForSingleObject(nint handle, uint timeout);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetExitCodeThread(nint handle, out uint result);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int CloseHandle(nint handle);

    private static void Verify(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine(name + "=ok");
    }

    private static void WindowsThread()
    {
        nint entry = Address(Load(5));
        GC.Collect();
        nint thread = CreateThread(0, 0, entry, 113, 0, 0);
        if (thread == 0) throw new InvalidOperationException("CreateThread failed");
        try
        {
            Verify(WaitForSingleObject(thread, 30000) == 0 && GetExitCodeThread(thread, out uint result) != 0
                && result == 346, "native-thread");
        }
        finally { CloseHandle(thread); }
    }

    private static void Observe(string name, Action action)
    {
        try
        {
            action();
            Console.WriteLine(name + "=accepted");
        }
        catch (Exception ex)
        {
            Console.WriteLine(name + "=" + ex.GetType().Name);
        }
    }

    public static void Main()
    {
        var callback = Load(0);
        nint p = Address(callback);
        nint q = Address(Load(1));
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Console.WriteLine("same-pointer=" + (p == Address(Load(0))));
        Console.WriteLine("generic-pointer=" + (p == Marshal.GetFunctionPointerForDelegate<Peer>((Peer)callback)));
        Console.WriteLine("separate-targets=" + (p != q));
        var first = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)p;
        var second = (delegate* unmanaged[Cdecl]<nint, nint, nint, nint>)q;
        nint high = nint.Size == 8 ? unchecked((nint)0x1234567800000000L) : 0x12340000;
        Verify(first(high + 17, 3, 20) == high + 45 && second(high + 17, 3, 20) == high + 69, "peer");
        var reverse = Marshal.GetDelegateForFunctionPointer<Peer>(p);
        Console.WriteLine("reverse-identity=" + ReferenceEquals(callback, reverse));
        Verify(reverse(high, 3, 20) == high + 30, "reverse-call");

        nint mixed = Address(Load(2));
        var mix = (delegate* unmanaged[Stdcall]<nint, nint, int, long, float, double, long>)mixed;
        const long input = -0x432100000008L;
        Verify(mix(21, 11, -5, input, 2.5f, 6.0) == input + 20, "mixed-stdcall");
        Console.WriteLine("mixed-pointer=" + (mixed == Marshal.GetFunctionPointerForDelegate<Mixed>((Mixed)Load(2))));
        var floating = (delegate* unmanaged[Cdecl]<double, float, int, double>)Address(Load(3));
        Verify(floating(1.25, 0.5f, -3) == -0.25, "double-return");
        var sink = (delegate* unmanaged[Cdecl]<nint, nint, nint, void>)Address(Load(4));
        sink(high, 3, 42);
        Verify(_stored == high + 45, "void-return");
        if (OperatingSystem.IsWindows()) WindowsThread();

        Observe("null", () => Address(null!));
        Observe("closed-generic", () => Address(new Generic<int>(Identity)));
        Observe("unsupported", () => Address(new Unsupported(SpanBody)));
        Observe("reverse-null", () => Marshal.GetDelegateForFunctionPointer<Peer>(0));
        GC.KeepAlive(Cache);
    }
}
