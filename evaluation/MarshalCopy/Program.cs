using System.Runtime.InteropServices;

RoundTrip<byte>([9, 3, 251, 8], Marshal.Copy, Marshal.Copy);
RoundTrip<char>(['a', '\u6771', '\u00e9', 'b'], Marshal.Copy, Marshal.Copy);
RoundTrip<short>([1, -2, 24567, 4], Marshal.Copy, Marshal.Copy);
RoundTrip<int>([1, -2, int.MaxValue, 4], Marshal.Copy, Marshal.Copy);
RoundTrip<long>([1, long.MinValue, 0x1122334455667788, 4], Marshal.Copy, Marshal.Copy);
RoundTrip<float>([1, -2.25f, 0.5f, 4], Marshal.Copy, Marshal.Copy);
RoundTrip<double>([1, -2.25, 0.5, 4], Marshal.Copy, Marshal.Copy);
RoundTrip<nint>([1, -2, 55555, 4], Marshal.Copy, Marshal.Copy);
Console.WriteLine("PASS 16 overloads");

byte[] bytes = [1, 2, 3, 4, 5];
unsafe
{
    fixed (byte* p = bytes)
    {
        Marshal.Copy(bytes, 0, (nint)(p + 1), 4);
        if (!bytes.AsSpan().SequenceEqual(new byte[] { 1, 1, 2, 3, 4 })) return 2;
        Marshal.Copy((nint)(p + 1), bytes, 0, 4);
        if (!bytes.AsSpan().SequenceEqual(new byte[] { 1, 2, 3, 4, 4 })) return 3;
    }
}
Console.WriteLine("PASS overlap");
nint block = Marshal.AllocHGlobal(16);
try
{
    Marshal.Copy(bytes, bytes.Length, block, 0);
    Marshal.Copy(block, bytes, bytes.Length, 0);
    Rejected(() => Marshal.Copy((byte[])null!, -1, 0, -1));
    Rejected(() => Marshal.Copy(0, (byte[])null!, -1, -1));
    Rejected(() => Marshal.Copy(bytes, 0, 0, 0));
    Rejected(() => Marshal.Copy(0, bytes, 0, 0));
    Rejected(() => Marshal.Copy(bytes, -1, block, 1));
    Rejected(() => Marshal.Copy(block, bytes, -1, 1));
    Rejected(() => Marshal.Copy(bytes, 0, block, -1));
    Rejected(() => Marshal.Copy(block, bytes, 0, -1));
    Rejected(() => Marshal.Copy(bytes, 4, block, 2));
    Rejected(() => Marshal.Copy(block, bytes, 4, 2));
}
finally { Marshal.FreeHGlobal(block); }
Console.WriteLine("PASS validation");
return 0;

static unsafe void RoundTrip<T>(T[] source, Action<T[], int, nint, int> write, Action<nint, T[], int, int> read)
    where T : unmanaged, IEquatable<T>
{
    T* block = stackalloc T[2];
    T[] dest = new T[4];
    write(source, 1, (nint)block, 2);
    read((nint)block, dest, 1, 2);
    if (!dest[0].Equals(default) || !dest[1].Equals(source[1]) ||
        !dest[2].Equals(source[2]) || !dest[3].Equals(default))
        throw new InvalidOperationException("Incorrect span or element width");
}

static void Rejected(Action call)
{
    try { call(); }
    catch (ArgumentNullException e) { Console.WriteLine("null " + e.ParamName); return; }
    catch (ArgumentOutOfRangeException e) { Console.WriteLine("range " + e.ParamName); return; }
    throw new InvalidOperationException("Expected an argument exception");
}
