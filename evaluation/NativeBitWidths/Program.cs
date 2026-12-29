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

    // A uint array load leaves an I4 stack slot. Constructing a UIntPtr
    // must still zero-extend it before the checked round-trip to UInt32.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Constructors(uint[] source)
    {
        var values = new UIntPtr[source.Length];
        for (int i = 0; i < source.Length; i++)
            values[i] = new UIntPtr(source[i]);
        for (int i = 0; i < values.Length; i++)
        {
            if (values[i].ToUInt64() != source[i] || values[i].ToUInt32() != source[i])
                throw new Exception("UIntPtr(uint)");
            int signed = unchecked((int)source[i]);
            if (new IntPtr(signed).ToInt64() != signed)
                throw new Exception("IntPtr(int)");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IntPtr Signed(long value) => new IntPtr(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static UIntPtr Unsigned(ulong value) => new UIntPtr(value);

    // Using the address of a local forces a direct call to the constructor.
    static long Read(ref IntPtr value) => value.ToInt64();
    static ulong Read(ref UIntPtr value) => value.ToUInt64();

    static void WideConstructors(bool inPlace)
    {
        foreach (long value in new long[] { long.MinValue, (long)int.MinValue - 1, int.MinValue, int.MaxValue, (long)int.MaxValue + 1, long.MaxValue })
        {
            bool fits = IntPtr.Size == 8 || (value >= int.MinValue && value <= int.MaxValue);
            try
            {
                long actual;
                if (inPlace)
                {
                    var local = new IntPtr(value);
                    actual = Read(ref local);
                }
                else actual = Signed(value).ToInt64();
                if (actual != value || !fits)
                    throw new Exception("IntPtr(long)");
            }
            catch (OverflowException) { if (fits) throw; }
        }
        foreach (ulong value in new ulong[] { uint.MaxValue, (ulong)uint.MaxValue + 1, ulong.MaxValue })
        {
            bool fits = UIntPtr.Size == 8 || value <= uint.MaxValue;
            try
            {
                ulong actual;
                if (inPlace)
                {
                    var local = new UIntPtr(value);
                    actual = Read(ref local);
                }
                else actual = Unsigned(value).ToUInt64();
                if (actual != value || !fits)
                    throw new Exception("UIntPtr(ulong)");
            }
            catch (OverflowException) { if (fits) throw; }
        }
    }

    static void Main()
    {
        Constructors([0U, 0x7fffffffU, 0x80000000U, 0xff123456U, uint.MaxValue]);
        WideConstructors(inPlace: false);
        WideConstructors(inPlace: true);
        long signed = long.MinValue;
        ulong unsigned = ulong.MaxValue;
        if (unchecked((nint)signed) != (IntPtr.Size == 8 ? signed : 0) || unchecked((nuint)unsigned) != nuint.MaxValue)
            throw new Exception("unchecked pointer cast");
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
