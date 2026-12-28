using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(ulong actual, ulong expected)
    {
        if (actual != expected)
            throw new InvalidOperationException($"mask {actual:X} differs from {expected:X}");
        Console.WriteLine(actual);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Floating(double negativeZero, double positiveNaN, double negativeNaN)
    {
        Check(Vector64.Create(negativeZero).ExtractMostSignificantBits(), 1);
        Check(Vector128.Create(double.NegativeInfinity, double.PositiveInfinity).ExtractMostSignificantBits(), 1);
        var d = Vector256.Create(0.0, negativeZero, positiveNaN, negativeNaN);
        Check(d.ExtractMostSignificantBits(), 0xa);
        Check(Vector512.Create(d, d).ExtractMostSignificantBits(), 0xaa);
        var f = Vector128.Create(-0.0f, 0.0f, BitConverter.Int32BitsToSingle(0x7fc01234),
            BitConverter.Int32BitsToSingle(unchecked((int)0xffc05678)));
        Check(f.ExtractMostSignificantBits(), 9);
        Check(Vector256.Create(f, f).ExtractMostSignificantBits(), 0x99);
        Check(Vector512.Create(float.NegativeInfinity).ExtractMostSignificantBits(), 0xffff);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Narrow(double maximum)
    {
        var lo = Vector256.Create(0.0, -0.0, maximum, -maximum);
        var hi = Vector256.Create(-1.25, 0.125, double.NaN, double.NegativeInfinity);
        var ordinary = Vector256.Narrow(lo, hi);
        var saturated = Vector256.NarrowWithSaturation(lo, hi);
        Check(ordinary.ExtractMostSignificantBits() & 0xbf, 0x9a);
        Check(saturated.ExtractMostSignificantBits() & 0xbf, 0x9a);
        if (ordinary.GetElement(2) != float.PositiveInfinity || saturated.GetElement(3) != float.NegativeInfinity ||
            ordinary.GetElement(4) != -1.25f || saturated.GetElement(5) != 0.125f ||
            !float.IsNaN(ordinary.GetElement(6)) || !float.IsNaN(saturated.GetElement(6)))
            throw new InvalidOperationException("double to float narrowing");
        var i = Vector128.Create(-50000, -32768, 32767, 50000);
        var j = Vector128.Create(1, -2, 3, -4);
        var packed = Vector128.NarrowWithSaturation(i, j);
        var wrapped = Vector128.Narrow(i, j);
        if (packed.GetElement(0) != short.MinValue || packed.GetElement(3) != short.MaxValue ||
            packed.GetElement(4) != 1 || packed.GetElement(7) != -4 || wrapped.GetElement(3) != unchecked((short)50000))
            throw new InvalidOperationException("integer narrowing");
        Check(packed.ExtractMostSignificantBits(), 0xa3);
        Check(wrapped.ExtractMostSignificantBits(), 0xaa);
        var u = Vector128.Create(0UL, ulong.MaxValue);
        var v = Vector128.Create(4294967296UL, 17UL);
        var clamped = Vector128.NarrowWithSaturation(u, v);
        var truncated = Vector128.Narrow(u, v);
        Check(clamped.GetElement(2), uint.MaxValue);
        Check(truncated.GetElement(2), 0);
        Check(clamped.GetElement(3), 17);
    }

    static void Main()
    {
        Narrow(double.MaxValue);
        Floating(BitConverter.Int64BitsToDouble(long.MinValue),
            BitConverter.Int64BitsToDouble(0x7ff8000000001234L),
            BitConverter.Int64BitsToDouble(unchecked((long)0xfff8000000005678UL)));
        Check(Vector64.Create((sbyte)-1).ExtractMostSignificantBits(), 0xff);
        Check(Vector128.Create((ushort)0x8000).ExtractMostSignificantBits(), 0xff);
        Check(Vector128.Create(0, int.MinValue, int.MaxValue, -1).ExtractMostSignificantBits(), 0xa);
        Check(Vector256.Create(ulong.MaxValue, 0UL, 1UL, 1UL << 63).ExtractMostSignificantBits(), 9);
        Check(Vector512.Create((byte)0x80).ExtractMostSignificantBits(), ulong.MaxValue);
        Check(Vector512<byte>.Zero.WithElement(63, (byte)0x80).ExtractMostSignificantBits(), 1UL << 63);
    }
}
