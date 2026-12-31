using System.Runtime.InteropServices;

static class Program
{
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Unicode)]
    delegate int MakeText([MarshalAs(UnmanagedType.LPUTF8Str)] out string utf8, out string wide);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    delegate void Empty(out string? value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)]
    delegate int Produce(out string value);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Inspect([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] int[] values, nint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int Update(ushort count,
        [In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0, SizeConst = 1)] ushort[] values);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int Fixed([MarshalAs(UnmanagedType.LPArray, SizeConst = 5)] byte[] values);

    [DllImport("ReturnInterop")]
    static extern int Receive(MakeText callback);
    [DllImport("ReturnInterop")]
    static extern int ReceiveEmpty(Empty callback);
    [DllImport("ReturnInterop")]
    static extern Produce GetProducer();
    [DllImport("ReturnInterop")]
    static extern int Counted(Inspect callback);
    [DllImport("ReturnInterop")]
    static extern int Change(Update callback);
    [DllImport("ReturnInterop")]
    static extern int Constant(Fixed callback);

    static int Text(out string utf8, out string wide)
    {
        utf8 = "🌰";
        wide = "水";
        GC.Collect();
        return 11;
    }

    static int Numbered(int[] data, nint length)
    {
        if (data.Length != length || length != 4 || data[0] != 3 || data[1] != -5 || data[3] != 13) return -1;
        data[0] = 100;
        return data.GetType() == typeof(int[]) ? 17 : -2;
    }

    static int Edit(ushort size, ushort[] data)
    {
        if (size != 2 || data.Length != 3 || data[1] != 11) return -1;
        data[0] = 131;
        data[2] = 65534;
        return 19;
    }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        Check(Receive(Text) == 11, "two string outputs");
        Check(ReceiveEmpty((out string? value) => value = null) == 1, "null string");
        Check(ReceiveEmpty((out string? value) => value = "") == 2, "empty string");
        var producer = GetProducer();
        Check(producer(out string result) == 3 && result == "hello", "native producer");
        Check(Counted(Numbered) == 17, "input array and native count");
        Check(Constant(bytes => bytes.Length == 5 && bytes[4] == 144 ? 23 : -2) == 23, "constant count");
        int status = Change(Edit);
        if (status != 19) Console.WriteLine("array callback status " + status);
        Check(status == 19, "array write-back and combined count");
        return 100;
    }
}
