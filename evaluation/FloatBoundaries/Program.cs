using System.Globalization;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void CheckSingle(int bits)
    {
        for (int offset = -1; offset <= 1; offset++)
        {
            float value = BitConverter.Int32BitsToSingle(bits + offset);
            Console.WriteLine(value.ToString());
            Console.WriteLine((-value).ToString("R"));
            Console.WriteLine(value.ToString("G9"));
        }
    }

    private static void CheckDouble(long bits)
    {
        for (int offset = -1; offset <= 1; offset++)
        {
            double value = BitConverter.Int64BitsToDouble(bits + offset);
            Console.WriteLine(value.ToString());
            Console.WriteLine((-value).ToString("R"));
            Console.WriteLine(value.ToString("G17"));
        }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        // Cover every finite power of two, including subnormals, and both
        // adjacent values. Explicit precision must still round normally.
        for (int bit = 0; bit < 23; bit++) CheckSingle(1 << bit);
        for (int exponent = 1; exponent < 255; exponent++) CheckSingle(exponent << 23);
        for (int bit = 0; bit < 52; bit++) CheckDouble(1L << bit);
        for (int exponent = 1; exponent < 2047; exponent++) CheckDouble((long)exponent << 52);
        // The last three finite values can first print as an overflowing decimal.
        CheckSingle(0x7f7ffffe);
        CheckDouble(0x7feffffffffffffeL);
        var format = new NumberFormatInfo { NumberDecimalSeparator = ",", NegativeSign = "~", PositiveSign = "!" };
        Console.WriteLine((-5.9604644775390625E-08).ToString("R", format));
        Console.WriteLine(1.54742505E+26f.ToString("G", format));
        Console.WriteLine((-0.0).ToString("G", format));
        Console.WriteLine((-float.Epsilon).ToString("R", format));
    }
}
