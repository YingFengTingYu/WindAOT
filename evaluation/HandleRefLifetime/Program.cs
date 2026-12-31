using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class Program
{
    sealed class Owner
    {
        ~Owner() => Interlocked.Increment(ref finalized);
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Visitor(nint a, nint b);

    [DllImport("HandleInterop", CallingConvention = CallingConvention.StdCall)]
    static extern nint Echo(HandleRef value);

    [DllImport("HandleInterop", CallingConvention = CallingConvention.StdCall, SetLastError = true)]
    static extern int Observe(HandleRef left, HandleRef right, Visitor check);

    [DllImport("HandleInterop", CallingConvention = CallingConvention.StdCall)]
    static extern void Write(HandleRef value, out nint result);

    static WeakReference? first, second;
    static int finalized, visits;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static HandleRef Wrap(nint value, out WeakReference weak)
    {
        var owner = new Owner();
        weak = new WeakReference(owner);
        return new HandleRef(owner, value);
    }

    static int Visit(nint a, nint b)
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        if (!first!.IsAlive || !second!.IsAlive || Volatile.Read(ref finalized) != 0)
            return -100;
        return ++visits == 1 ? (a == 17 && b == -3 ? 1 : -1)
                             : (b == 17 && a == -3 ? 2 : -2);
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        nint high = unchecked((nint)0xfedcba9876543210UL);
        Check(Echo(default) == 0, "zero");
        Check(Echo(new HandleRef(null, -1)) == -1, "null wrapper");
        var marker = new object();
        var value = new HandleRef(marker, high);
        Check(Echo(value) == high, "native width");
        Write(value, out nint stored);
        Check(stored == high, "void import");
        Check(value.Wrapper == marker && value.Handle == high, "unchanged input");
        int result = Observe(Wrap(17, out first), Wrap(-3, out second), Visit);
        int error = Marshal.GetLastWin32Error();
        Check(visits == 2 && result == 3, "two wrappers survive callback collections");
        Check(error == 531, "last error");
        return 100;
    }
}
