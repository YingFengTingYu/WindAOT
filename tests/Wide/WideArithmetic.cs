using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

// Emit a digest of both halves for differential testing against the .NET host.
// Avoid decimal formatting so the same checks also work on the portable runtime.
internal static class WideArithmetic
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Packed
    {
        public byte Tag;
        public long Signed;
        public ulong Unsigned;
    }

    private static ulong hash;
    private static void Mix(ulong word) => hash = unchecked((hash ^ word) * 1099511628211UL);
    private static void Both(UInt128 value)
    {
        Mix((ulong)value);
        Mix((ulong)(value >> 64));
    }

    private static void Pair(UInt128 x, UInt128 y)
    {
        var packed = new Packed { Tag = 73 };
        Mix((ulong)Math.BigMul((long)x, (long)y, out packed.Signed));
        Mix(Math.BigMul((ulong)x, (ulong)y, out packed.Unsigned));
        Mix((ulong)packed.Signed);
        Mix(packed.Unsigned);
        Mix(packed.Tag);
        Mix((ulong)Math.BigMul((int)x, (int)y));
        Mix(Math.BigMul((uint)x, (uint)y));
        Both((UInt128)Math.BigMul((long)x, (long)y));
        Both(Math.BigMul((ulong)x, (ulong)y));
        Both(x + y);
        Both(x - y);
        Both(x * y);
        Int128 a = (Int128)x, b = (Int128)y;
        Both((UInt128)(a + b));
        Both((UInt128)(a - b));
        Both((UInt128)(a * b));
        Both((UInt128)(-a));
        if (y != 0)
        {
            Both(x / y);
            Both(x % y);
        }
        try { Both((UInt128)(a / b)); }
        catch (DivideByZeroException) { Mix(11); }
        catch (OverflowException) { Mix(12); }
        try { Both((UInt128)(a % b)); }
        catch (DivideByZeroException) { Mix(13); }
        catch (OverflowException) { Mix(14); }
    }

    internal static void Check()
    {
        hash = 14695981039346656037UL;
        try { Math.BigMul(-3L, 2L, out Unsafe.NullRef<long>()); }
        catch (NullReferenceException) { Mix(21); }
        try { Math.BigMul(3UL, 2UL, out Unsafe.NullRef<ulong>()); }
        catch (NullReferenceException) { Mix(22); }
        try { Math.DivRem(5, 2, out Unsafe.NullRef<int>()); }
        catch (NullReferenceException) { Mix(23); }
        // DivRem must compute the quotient before writing the remainder.
        try { Math.DivRem(5L, 0L, out Unsafe.NullRef<long>()); }
        catch (DivideByZeroException) { Mix(24); }
        UInt128 top = (UInt128)1 << 127, word = (UInt128)1 << 64;
        UInt128[] values = [0, 1, 2, 3, uint.MaxValue, (ulong)long.MaxValue, word >> 1, word - 1,
            word, word + 1, top - 1, top, top + 1, UInt128.MaxValue - 1, UInt128.MaxValue];
        int[] shifts = [int.MinValue, -129, -65, -1, 0, 1, 31, 32, 63, 64, 65, 95, 127, 128, 129, int.MaxValue];
        foreach (UInt128 x in values)
        {
            foreach (UInt128 y in values) Pair(x, y);
            foreach (int shift in shifts)
            {
                Both(x << shift);
                Both(x >> shift);
                Both((UInt128)((Int128)x << shift));
                Both((UInt128)((Int128)x >> shift));
                Both((UInt128)((Int128)x >>> shift));
            }
        }
        // Include negative dividends and divisors, multi-word quotients, and
        // products where both cross terms contribute to the high half.
        ulong seed = 37;
        for (int i = 0; i < 512; i++)
        {
            seed = unchecked(seed * 6364136223846793005UL + 1);
            UInt128 x = ((UInt128)seed << 64) | ~seed;
            seed = unchecked(seed * 6364136223846793005UL + 1);
            Pair(x, seed);
            Pair(x, (UInt128)(Int128)(long)seed);
            Pair(x, ((UInt128)seed << 64) | (seed >> 7));
        }
        Console.WriteLine(hash);
    }
}
