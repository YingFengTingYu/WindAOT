using System.Runtime.InteropServices;

sealed class Token : SafeHandle
{
    public int Released;
    public static int Created;
    public static bool Fail;

    // Only the marshaler constructs the output object.
    public Token() : base(IntPtr.Zero, ownsHandle: true)
    {
        if (Fail) throw new InvalidOperationException("constructor");
        Created++;
    }

    public override bool IsInvalid => handle == 0;
    protected override bool ReleaseHandle()
    {
        Interlocked.Increment(ref Released);
        return true;
    }
}

static class Program
{
    sealed class Box
    {
        public Token Item = null!;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Visitor(nint value);

    [DllImport("SafeInterop", SetLastError = true)]
    static extern void Fill(out Token slot, nint next);

    [DllImport("SafeInterop")]
    static extern nint Exchange(ref Token slot, nint next);

    [DllImport("SafeInterop", EntryPoint = "Exchange")]
    static extern nint Read([In] ref Token slot, nint ignored);

    [DllImport("SafeInterop", EntryPoint = "Exchange")]
    static extern nint ReadBase([In] ref SafeHandle slot, nint ignored);

    [DllImport("SafeInterop", EntryPoint = "Exchange")]
    static extern nint Replace([In, Out] ref Token slot, nint next);

    [DllImport("SafeInterop", SetLastError = true)]
    static extern int Visit(ref Token slot, nint next, Visitor inspect);

    [DllImport("SafeInterop")]
    static extern void Split(out Token first, out Token second);

    static Token original = null!;
    static int expectedCount;

    static int During(nint value)
    {
        original.Dispose();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return original.Released == 0 && value == 23 && Token.Created == expectedCount ? 1 : -1;
    }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        nint high = unchecked((nint)0xfedcba9876543210UL);
        var box = new Box();
        Fill(out box.Item, high);
        int error = Marshal.GetLastWin32Error();
        var first = box.Item;
        Check(first.DangerousGetHandle() == high && !first.IsInvalid, "heap field out");
        Check(error == 473, "last error after void");
        int before = Token.Created;
        Check(Exchange(ref box.Item, high) == high && box.Item == first, "no change keeps identity");
        Check(Token.Created == before + 1, "ref preallocates a wrapper");
        Check(Read(ref box.Item, 21) == high && box.Item == first && first.DangerousGetHandle() == high,
            "input only");
        if (args.Length != 0 && args[0] == "base")
        {
            SafeHandle view = first;
            Check(ReadBase(ref view, 22) == high && view == first && Token.Created == before + 1,
                "input only through abstract base");
        }
        Check(Replace(ref box.Item, 23) == high && box.Item != first && box.Item.DangerousGetHandle() == 23,
            "changed handle");
        Check(first.Released == 0 && !first.IsClosed, "caller owns original");
        first.Dispose();
        first.Dispose();
        Check(first.Released == 1, "release once");

        original = box.Item;
        expectedCount = Token.Created + 1;
        int result = Visit(ref box.Item, 29, During);
        error = Marshal.GetLastWin32Error();
        Check(result == 1 && original.Released == 1, "callback disposal deferred");
        Check(error == 474 && box.Item.DangerousGetHandle() == 29, "last error and callback output");
        var prior = box.Item;
        Check(Exchange(ref box.Item, 0) == 29 && box.Item != prior && box.Item.IsInvalid, "zero replacement");
        prior.Dispose();
        box.Item.Dispose();
        Check(prior.Released == 1 && box.Item.Released == 0, "invalid handle skips close");
        Fill(out Token zero, 0);
        Check(zero.IsInvalid && !zero.IsClosed, "out zero is a wrapper");
        zero.Dispose();

        Split(out var left, out var right);
        Check(left.DangerousGetHandle() == 41 && right.DangerousGetHandle() == 42, "multiple outputs");
        left.Dispose();
        right.Dispose();
        try { Exchange(ref left, 43); throw new Exception("disposed"); }
        catch (ObjectDisposedException) { }
        Check(left.Released == 1 && right.Released == 1, "failed borrow");
        if (args.Length == 0 || args[0] != "throw") return 100;
        Fill(out Token borrowed, 51);
        var saved = borrowed;
        Token.Fail = true;
        try { Exchange(ref borrowed, 52); throw new Exception("missing constructor failure"); }
        catch (InvalidOperationException) { }
        finally { Token.Fail = false; }
        Check(saved == borrowed && saved.DangerousGetHandle() == 51, "failed constructor preserves input");
        saved.Dispose();
        Check(saved.Released == 1, "failed constructor unwinds borrow");
        return 100;
    }
}
