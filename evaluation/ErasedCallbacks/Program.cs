using System.Runtime.InteropServices;

static class Program
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    delegate int Text(string s);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int ScalarCallback(int x);

    [StructLayout(LayoutKind.Sequential)]
    struct First { public int Tag; public Delegate? Fn; }

    [StructLayout(LayoutKind.Sequential)]
    struct Second { public int Tag; public MulticastDelegate? Fn; }

    [DllImport("EraseInterop")]
    static extern int Run(Delegate? callback);
    [DllImport("EraseInterop", EntryPoint = "Run")]
    static extern int Multi(MulticastDelegate? callback);
    [DllImport("EraseInterop")]
    static extern int Field(First entry);
    [DllImport("EraseInterop", EntryPoint = "Field")]
    static extern int FieldMulti(Second entry);
    [DllImport("EraseInterop")]
    static extern int Scalar([MarshalAs(UnmanagedType.FunctionPtr)] Delegate callback);
    [DllImport("EraseInterop")]
    static extern nint Address(Delegate callback);

    sealed class Receiver
    {
        public int Calls;
        public int First(string s) => s == "hello" ? ++Calls : -1;
        public int Last(string s) => s == "hello" ? 100 + ++Calls : -1;
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        var obj = new Receiver();
        Text a = obj.First;
        Text b = obj.Last;
        Check(Run(a) == 1 && Multi(b) == 102, "base parameters");
        Check(Run(null) == -1 && Multi(null) == -1, "null parameters");
        Check(Field(new First { Tag = 8, Fn = a }) == 11, "Delegate field");
        Check(FieldMulti(new Second { Tag = 8, Fn = b }) == 112, "MulticastDelegate field");
        Check(Field(new First { Tag = 15 }) == 14, "null field");
        var chain = a + b;
        Check(Multi(chain) == 106 && obj.Calls == 6, "multicast ordering");
        Check(Scalar(new ScalarCallback(x => x + 10)) == 33, "second signature");
        Check(Address(a) == Marshal.GetFunctionPointerForDelegate(a) && Address(a) != Address(b),
            "typed and erased addresses");
        GC.KeepAlive(chain);
        return 100;
    }
}
