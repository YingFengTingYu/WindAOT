using System.Runtime.InteropServices;

static class Program
{
    sealed class Box
    {
        public byte[] Data = null!;
        public byte Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point { public int X, Y; }

    [DllImport("ArrayInterop", SetLastError = true)]
    static extern int Bytes([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] out byte[] data, out byte count);

    [DllImport("ArrayInterop")]
    static extern void Fixed([MarshalAs(UnmanagedType.LPArray, SizeConst = 3)] out int[] data);

    [DllImport("ArrayInterop", EntryPoint = "Fixed")]
    static extern void One([MarshalAs(UnmanagedType.LPArray)] out int[] data);

    [DllImport("ArrayInterop")]
    static extern void Plus(short count,
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0, SizeConst = 1)] out int[] data);

    [DllImport("ArrayInterop")]
    static extern int Inspect([In, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ref int[] data, int count);

    [DllImport("ArrayInterop", EntryPoint = "Inspect")]
    static extern int Update([In, Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] ref int[] data, int count);

    [DllImport("ArrayInterop")]
    static extern int Grow(
        [MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1, ArraySubType = UnmanagedType.I4)] ref int[] data,
        ref int count);

    [DllImport("ArrayInterop")]
    static extern void Points([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] out Point[] data, nint size);

    [DllImport("ArrayInterop")]
    static extern void None([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] out byte[]? data, out int count);

    [DllImport("ArrayInterop")]
#if BAD_INDEX
    static extern void Count([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 2)] out byte[] data, long count);
#elif BAD_COUNT
    static extern void Count([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] out byte[] data, double count);
#elif BAD_WIDTH
    static extern void Count([MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.I4, SizeParamIndex = 1)]
        out byte[] data, long count);
#else
    static extern void Count([MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 1)] out byte[] data, long count);
#endif

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main(string[] args)
    {
        var box = new Box();
        int ret = Bytes(out box.Data, out box.Size);
        int error = Marshal.GetLastWin32Error();
        Check(ret == 7 && box.Size == 131 && box.Data.Length == 131, "unsigned byref count");
        Check(box.Data[0] == 5 && box.Data[130] == 135 && box.Data.GetType() == typeof(byte[]), "byte data and identity");
        Check(error == 813, "last error");
        Fixed(out int[] three);
        Check(three.Length == 3 && three[0] == -89 && three[2] == 205, "constant size");
        One(out int[] single);
        Check(single.Length == 1 && single[0] == -89, "default size");
        Plus(2, out three);
        Check(three.Length == 3 && three[1] == 61, "parameter zero plus constant");
        var array = new[] { 11, 12, 13 };
        var before = array;
        Check(Inspect(ref array, 3) == 9 && array == before && array[1] == 12, "input only");
        Check(Update(ref array, 3) == 9 && array != before && array[1] == -24 && before[1] == 12, "unchanged pointer");
        array = new[] { -3, 4 };
        int length = array.Length;
        Check(Grow(ref array, ref length) == 10 && length == 4 && array.Length == length, "post-call length");
        Check(array[0] == -3 && array[1] == 4 && array[2] == 5 && array[3] == 6, "reallocation");
        Points(out Point[] points, 2);
        Check(points.GetType() == typeof(Point[]) && points.Length == 2 &&
            points[0].X == 21 && points[0].Y == -34 && points[1].Y == 89, "record array and native count");
        Count(out var narrow, 1);
        Check(narrow.Length == 1 && narrow[0] == 1, "64-bit length");
        if (args.Length != 0)
        {
            foreach (long bad in new[] { -1L, (long)int.MaxValue + 1, long.MaxValue })
            {
                bool rejected = false;
                try { Count(out _, bad); }
                catch (OverflowException) { rejected = true; }
                Check(rejected, "checked length " + bad);
            }
        }
        None(out var none, out int size);
        if (none != null || size != 0) Console.WriteLine($"native count {size}, managed length {none?.Length ?? -1}");
        Check(none == null && size == 0, "null pointer");
        return 100;
    }
}
