using System.Runtime.CompilerServices;

static class Program
{
    // Cover an RVA-backed ReadOnlySpan and a regular initialized array.
    static ReadOnlySpan<double> Values => [
        0.0, -0.0, 0.5, -0.5, 1.005, -2.675, 2.5, 3.5, 1.234567890123456,
        9999999999999998.0, 1e16, double.NaN, double.NegativeInfinity
    ];

    static long Mix(long hash, long bits) => unchecked(hash * 16777619 ^ bits);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Sweep(float[] values, MidpointRounding mode)
    {
        long hash = 17;
        foreach (double x in Values)
            for (int digits = 0; digits <= 15; digits++)
            {
                hash = Mix(hash, BitConverter.DoubleToInt64Bits(Math.Round(x, digits, mode)));
                if (mode == MidpointRounding.ToEven)
                    hash = Mix(hash, BitConverter.DoubleToInt64Bits(Math.Round(x, digits)));
            }
        foreach (float x in values)
            for (int digits = 0; digits <= 6; digits++)
            {
                hash = Mix(hash, BitConverter.SingleToInt32Bits(MathF.Round(x, digits, mode)));
                if (mode == MidpointRounding.ToEven)
                    hash = Mix(hash, BitConverter.SingleToInt32Bits(MathF.Round(x, digits)));
            }
        return hash;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Probe(bool single, double x, int digits, MidpointRounding mode, bool messages)
    {
        try
        {
            Console.WriteLine(single
                ? BitConverter.SingleToInt32Bits(MathF.Round((float)x, digits, mode))
                : BitConverter.DoubleToInt64Bits(Math.Round(x, digits, mode)));
        }
        catch (ArgumentException e)
        {
            Console.WriteLine($"{e.HResult} {e.ParamName}");
            if (messages) Console.WriteLine(e.Message);
        }
    }

    static void Main(string[] args)
    {
        float[] values = [0f, -0f, 0.5f, -0.5f, 1.005f, -2.675f, 2.5f, 3.5f, 1.234567f,
            99999992f, 1e8f, float.NaN, float.PositiveInfinity];
        for (int i = 0; i <= 4; i++)
            Console.WriteLine(Sweep(values, (MidpointRounding)i));

        // .NET 10 checks the upper digit bound and validates mode only
        // when rounding is necessary. .NET 11 validates mode up front.
        bool messages = args is ["--messages"];
        const MidpointRounding invalid = (MidpointRounding)(-1);
        foreach (bool single in new[] { false, true })
        {
            int limit = single ? 7 : 16;
            Probe(single, 1.5, -1, MidpointRounding.ToEven, messages);
            Probe(single, 1.5, limit, MidpointRounding.ToEven, messages);
            Probe(single, 1.5, 2, (MidpointRounding)5, messages);
            Probe(single, double.PositiveInfinity, 2, invalid, messages);
            Probe(single, single ? 1e8 : 1e16, 2, invalid, messages);
            Probe(single, 0.5, limit, invalid, messages);
            Probe(single, 0.5, -1, invalid, messages);
        }
    }
}
