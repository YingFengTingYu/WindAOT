using System.Numerics;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Counts<T>(T one, T high, T zero, T all, T bits) where T : IBinaryInteger<T>
    {
        Console.WriteLine(T.LeadingZeroCount(one) == bits - one);
        Console.WriteLine(T.LeadingZeroCount(high) == zero);
        Console.WriteLine(T.LeadingZeroCount(zero) == bits);
        Console.WriteLine(T.TrailingZeroCount(zero) == bits);
        Console.WriteLine(T.TrailingZeroCount(high) == bits - one);
        Console.WriteLine(T.PopCount(all) == bits);
        Console.WriteLine(T.Log2(one) == zero);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Shifts<T>(T one, T high, T all, int width) where T : IBinaryInteger<T>
    {
        Console.WriteLine(T.RotateLeft(high, 1) == one);
        Console.WriteLine(T.RotateRight(one, 1) == high);
        Console.WriteLine(T.RotateLeft(one, -1) == high);
        Console.WriteLine(T.RotateRight(high, -1) == one);
        Console.WriteLine(T.RotateLeft(high, int.MinValue) == high);
        Console.WriteLine(T.RotateRight(one, width) == one);
        Console.WriteLine(T.RotateLeft(one, int.MaxValue) == high);
        Console.WriteLine((one << width) == one);
        Console.WriteLine((high >> width) == high);
        Console.WriteLine((all >>> (width - 1)) == one);
        Console.WriteLine((all >>> width) == all);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Indirect(Func<nuint, int> leading, Func<nuint, int> trailing,
        Func<nuint, int, nuint> left, Func<nuint, int, nuint> right, nuint high, int bits)
    {
        Console.WriteLine(leading(1) == bits - 1);
        Console.WriteLine(trailing(0) == bits);
        Console.WriteLine(left(high, 1) == 1);
        Console.WriteLine(right(1, 1) == high);
    }

    static void Main()
    {
        int bits = IntPtr.Size * 8;
        nuint high = (nuint)1 << (bits - 1);
        Console.WriteLine(BitOperations.LeadingZeroCount((nuint)1) == bits - 1);
        Console.WriteLine(BitOperations.LeadingZeroCount(high) == 0);
        Console.WriteLine(BitOperations.LeadingZeroCount((nuint)0) == bits);
        Console.WriteLine(BitOperations.TrailingZeroCount((nuint)0) == bits);
        Console.WriteLine(BitOperations.TrailingZeroCount((nint)0) == bits);
        Console.WriteLine(BitOperations.PopCount(nuint.MaxValue) == bits);
        Console.WriteLine(BitOperations.Log2(high) == bits - 1);
        Console.WriteLine(BitOperations.RotateRight((nuint)1, 1) == high);
        Console.WriteLine(BitOperations.RotateLeft(high, 1) == 1);
        Console.WriteLine(BitOperations.RoundUpToPowerOf2(high + 1) == 0);
        Console.WriteLine(BitOperations.RoundUpToPowerOf2(high - 1) == high);
        Console.WriteLine(BitOperations.RoundUpToPowerOf2((nuint)0) == 0);
        Console.WriteLine(nint.LeadingZeroCount(0) == bits);
        Console.WriteLine(nuint.TrailingZeroCount(0) == (nuint)bits);
        Console.WriteLine(nint.RotateRight(1, 1) == nint.MinValue);
        Console.WriteLine(nuint.RotateLeft(high, 1) == 1);
        Indirect(BitOperations.LeadingZeroCount, BitOperations.TrailingZeroCount,
            BitOperations.RotateLeft, BitOperations.RotateRight, high, bits);
        Counts<nint>((nint)1, nint.MinValue, 0, -1, bits);
        Counts<nuint>((nuint)1, high, 0, nuint.MaxValue, (nuint)bits);
        Counts(1, int.MinValue, 0, -1, 32);
        Counts<ulong>(1UL, 1UL << 63, 0, ulong.MaxValue, 64);
        Shifts<nint>((nint)1, nint.MinValue, -1, bits);
        Shifts<nuint>((nuint)1, high, nuint.MaxValue, bits);
        Shifts(1, int.MinValue, -1, 32);
        Shifts(1UL, 1UL << 63, ulong.MaxValue, 64);
        Console.WriteLine(BitOperations.LeadingZeroCount(0UL) == 64);
        Console.WriteLine(BitOperations.TrailingZeroCount(0U) == 32);
        Console.WriteLine(BitOperations.RotateRight(1U, 1) == 0x80000000U);
        Console.WriteLine(BitOperations.RotateRight(1UL, 1) == (1UL << 63));
    }
}
