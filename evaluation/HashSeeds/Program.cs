using System.Runtime.CompilerServices;

// This method has CoreLib's exact name and signature but belongs to the app.
static unsafe class Interop
{
    public static int Calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static void GetRandomBytes(byte* buffer, int length)
    {
        Calls++;
        for (int i = 0; i < length; i++)
            buffer[i] = (byte)(Calls + i);
    }
}

static class Program
{
    unsafe delegate void Fill(byte* buffer, int length);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Combine(int value) => HashCode.Combine(value, 21, 37, 42, 123);

    static int Incremental(int value)
    {
        var code = new HashCode();
        code.Add(value);
        code.Add("sample", StringComparer.Ordinal);
        code.Add(17);
        code.Add(36);
        code.Add(273);
        return code.ToHashCode();
    }

    static unsafe void Main()
    {
        byte* data = stackalloc byte[7];
        Interop.GetRandomBytes(data, 7);
        if (Interop.Calls != 1 || data[0] != 1 || data[6] != 7)
            throw new InvalidOperationException("direct call");
        Fill viaDelegate = Interop.GetRandomBytes;
        viaDelegate(data, 7);
        if (Interop.Calls != 2 || data[0] != 2 || data[6] != 8)
            throw new InvalidOperationException("delegate call");
        Console.WriteLine($"app {Interop.Calls} {data[0]} {data[6]}");

        // Check stability within this process. Seed values vary between runs.
        int first = Combine(9), second = Incremental(9);
        var map = new Dictionary<(int, int), string> { [(first, second)] = "found" };
        GC.Collect();
        for (int i = 0; i < 64; i++)
            if (Combine(9) != first || Incremental(9) != second || Interop.Calls != 2)
                throw new InvalidOperationException("seed lifetime");
        Console.WriteLine(map[(Combine(9), Incremental(9))]);
    }
}
