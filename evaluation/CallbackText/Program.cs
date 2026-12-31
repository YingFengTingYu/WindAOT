using System.Runtime.InteropServices;

static class Program
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    delegate int Text(string? value);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
    delegate int Wide(string value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    delegate int Utf8([MarshalAs(UnmanagedType.LPUTF8Str)] string value);

    [DllImport("CallbackInterop", SetLastError = true)]
    static extern Text? GetText(int enabled);
    [DllImport("CallbackInterop")]
    [return: MarshalAs(UnmanagedType.FunctionPtr)]
    static extern Wide GetWide();
    [DllImport("CallbackInterop")]
    static extern Text? Identity(Text? callback);
    [DllImport("CallbackInterop")]
    static extern int Observe(Text? callback);
    [DllImport("CallbackInterop")]
    static extern int ObserveWide(Wide callback);
    [DllImport("CallbackInterop")]
    static extern int ObserveUtf8(Utf8 callback);
    [DllImport("CallbackInterop")]
    static extern int Exchange(ref Text? callback);
    [DllImport("CallbackInterop", EntryPoint = "Exchange")]
    static extern int InputOnly([In] ref Text? callback);
    [DllImport("CallbackInterop")]
    static extern void Fill(out Text callback);
    [DllImport("CallbackInterop")]
    static extern void Reset(ref Text? callback);
    [DllImport("CallbackInterop")]
    static extern int IsNative(Text callback);

    sealed class Receiver
    {
        public Text? Callback;
        public int Visits;
        public int Visit(string? text)
        {
            GC.Collect();
            Visits++;
            return text == null ? 5 : text == "hello" ? 7 : -1;
        }
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        var native = GetText(1)!;
        int error = Marshal.GetLastWin32Error();
        Check(native("native") == 31 && native(null) == 101, "native return");
        Check(error == 827, "last error");
        Check(GetText(0) == null, "null return");
        Check(GetWide()("水") == 32, "Unicode import");
        Check(IsNative(native) == 1, "native address round trip");
        var obj = new Receiver();
        Text callback = obj.Visit;
        Check(Observe(callback) == 12 && obj.Visits == 2, "callback and borrowed string");
        Check(Observe(null) == 3 && Identity(null) == null, "null input");
        Check(ObserveWide(s => s == "水" ? 13 : -1) == 13, "Unicode callback");
        Check(ObserveUtf8(s => s == "🌰" ? 14 : -1) == 14, "UTF-8 override");
        Check(ReferenceEquals(Identity(callback), callback), "managed address round trip");
        var address = Marshal.GetFunctionPointerForDelegate(callback);
        Check(ReferenceEquals(Marshal.GetDelegateForFunctionPointer<Text>(address), callback),
            "Marshal pointer identity");
        obj.Callback = callback;
        Check(InputOnly(ref obj.Callback) == 7 && obj.Callback == callback, "input only");
        Check(Exchange(ref obj.Callback) == 7 && obj.Callback!("native") == 31, "replace managed callback");
        Reset(ref obj.Callback);
        Check(obj.Callback == null, "reset to null");
        Check(Exchange(ref obj.Callback) == 0 && obj.Callback!("native") == 31, "replace null");
        Fill(out var output);
        Check(output("native") == 31, "output only");
        GC.KeepAlive(callback);
        return 100;
    }
}
