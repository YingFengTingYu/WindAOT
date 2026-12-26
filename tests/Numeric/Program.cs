static class Program
{
    private static ulong hash = 0x1234567887654321UL;

    static void Mix(ulong x) => hash = unchecked((hash ^ x) * 1114111);
    static void Signed(long x) => Mix(unchecked((ulong)x));

    static void Test(int a, int b)
    {
        Signed(a + b); Signed(a - b); Signed(a * b);
        Signed((sbyte)a); Signed((byte)a); Signed((short)a); Signed((ushort)a);
        Mix((uint)a); Signed((long)a); Mix((ulong)a); Mix((ulong)(uint)a);
        Mix((uint)a >> b); Signed(a >> b); Signed(a << b);
        Signed(a < b ? a : b);
        Mix((uint)a >= (uint)b ? (uint)b : (uint)a);
        try { Signed(checked(a + b)); } catch (OverflowException) { Mix(111); }
        try { Signed(checked(a - b)); } catch (OverflowException) { Mix(112); }
        try { Signed(checked(a * b)); } catch (OverflowException) { Mix(113); }
        try { Signed(checked((byte)a)); } catch (OverflowException) { Mix(114); }
        try { Signed(checked((sbyte)a)); } catch (OverflowException) { Mix(115); }
        try { Signed(checked((int)unchecked((uint)a))); } catch (OverflowException) { Mix(116); }
        try { Mix(checked((ulong)a)); } catch (OverflowException) { Mix(117); }
        try { Signed(a / b); } catch (OverflowException) { Mix(118); } catch (DivideByZeroException) { Mix(119); }
        try { Signed(a % b); } catch (OverflowException) { Mix(120); } catch (DivideByZeroException) { Mix(121); }
    }

    static void TestWide(long a, long b)
    {
        Signed(a + b); Signed(a - b); Signed(a * b);
        Signed((int)a); Mix((uint)b);
        Signed(a << (int)b); Signed(a >> (int)b); Mix((ulong)a >> (int)b);
        try { Signed(checked(a + b)); } catch (OverflowException) { Mix(200); }
        try { Signed(checked(a - b)); } catch (OverflowException) { Mix(201); }
        try { Signed(checked(a * b)); } catch (OverflowException) { Mix(202); }
        try { Signed(checked((int)a)); } catch (OverflowException) { Mix(203); }
        try { Mix(checked((uint)a)); } catch (OverflowException) { Mix(204); }
        try { Mix(checked((uint)unchecked((ulong)a))); } catch (OverflowException) { Mix(205); }
        try { Signed(a / b); } catch (OverflowException) { Mix(206); } catch (DivideByZeroException) { Mix(207); }
        try { Signed(a % b); } catch (OverflowException) { Mix(208); } catch (DivideByZeroException) { Mix(209); }
        ulong x = (ulong)a, y = (ulong)b;
        try { Mix(checked(x + y)); } catch (OverflowException) { Mix(210); }
        try { Mix(checked(x - y)); } catch (OverflowException) { Mix(211); }
        try { Mix(checked(x * y)); } catch (OverflowException) { Mix(212); }
    }

    static void Float(double x)
    {
        Signed((int)x); Signed((long)x); Mix((uint)x); Mix((ulong)x);
        Signed((short)x); Signed((byte)x);
        try { Signed(checked((int)x)); } catch (OverflowException) { Mix(301); }
        try { Mix(checked((uint)x)); } catch (OverflowException) { Mix(302); }
        try { Signed(checked((long)x)); } catch (OverflowException) { Mix(303); }
        try { Mix(checked((ulong)x)); } catch (OverflowException) { Mix(304); }
        try { Mix(checked((byte)x)); } catch (OverflowException) { Mix(305); }
        Signed(x < 0.0 ? -1 : x >= 0.0 ? 1 : 0);
        Signed(x != 0 ? 7 : 3);
    }

    static void Main()
    {
        int[] small = [int.MinValue, int.MinValue + 1, short.MinValue, -256, -1, 0, 1, 2, 63, 128, 255, 256, 65537, int.MaxValue];
        foreach (int a in small) foreach (int b in small) Test(a, b);
        Console.WriteLine(hash);
        long[] wide = [long.MinValue, long.MinValue + 1, -4294967296L, -1, 0, 1, 63, int.MaxValue, uint.MaxValue, 4294967296L, long.MaxValue];
        foreach (long a in wide) foreach (long b in wide) TestWide(a, b);
        Console.WriteLine(hash);
        double[] fp = [double.NaN, double.PositiveInfinity, double.NegativeInfinity, double.MinValue, double.MaxValue,
            -9223372036854775808.0, -2147483648.0, -65535.6, -123.5, -1.0, -0.1, -0.0, 1, 3.125, 256.1,
            2147483648.0, 4294967296.0, 9223372036854775808.0, 18446744073709551616.0];
        foreach (double x in fp) Float(x);
        Console.WriteLine(hash);
    }
}
