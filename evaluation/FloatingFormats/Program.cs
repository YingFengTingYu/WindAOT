using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

static class Program
{
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Format<T>(T value, string format, NumberFormatInfo provider)
        where T : ISpanFormattable, IUtf8SpanFormattable
    {
        string result = value.ToString(format, provider);
        Span<char> chars = stackalloc char[512];
        Span<byte> bytes = stackalloc byte[1024];
        Validate(value, result, format, provider, chars, bytes);
        ISpanFormattable box = value;
        if (box.ToString(format, provider) != result ||
            !box.TryFormat(chars, out int n, format, provider) || new string(chars[..n]) != result ||
            !((IUtf8SpanFormattable)box).TryFormat(bytes, out int b, format, provider) ||
            Encoding.UTF8.GetString(bytes[..b]) != result)
            throw new InvalidOperationException("boxed " + format);
        return result;
    }

    private static void Validate<T>(T value, string result, string format, NumberFormatInfo provider,
        Span<char> chars, Span<byte> bytes)
        where T : ISpanFormattable, IUtf8SpanFormattable
    {
        if (!value.TryFormat(chars, out int n, format, provider) || new string(chars[..n]) != result ||
            !value.TryFormat(bytes, out int b, format, provider) || Encoding.UTF8.GetString(bytes[..b]) != result)
            throw new InvalidOperationException("span " + format);
        if (result.Length != 0 &&
            (value.TryFormat(chars[..(n - 1)], out n, format, provider) || n != 0 ||
             value.TryFormat(bytes[..(b - 1)], out b, format, provider) || b != 0))
            throw new InvalidOperationException("capacity " + format);
    }

    private static void Invalid(Func<string> f)
    {
        try { Console.WriteLine("unexpected " + f()); }
        catch (FormatException e) { Console.WriteLine(e.Message); }
    }

    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = Invariant;
        CultureInfo.CurrentUICulture = Invariant;
        var info = NumberFormatInfo.InvariantInfo;
        Invalid(() => 13.25f.ToString("D4"));
        Invalid(() => 1d.ToString("Q", Invariant));
        Invalid(() => $"{42.5:B}");
        Invalid(() => string.Format(Invariant, "{0:k5}", 42.5f));
        Invalid(() => ((IFormattable)42.5).ToString("q2", Invariant));
        Invalid(() => 42.5f.TryFormat(Span<char>.Empty, out _, "d1").ToString());
        Invalid(() => 42.5.TryFormat(Span<byte>.Empty, out _, "X1000000000").ToString());

        foreach (var spec in new[] { "X", "x3", "R", "r4", "G", "G1", "E9", "P1", "N", "X0 kg", "Q0 kg" })
        {
            Console.WriteLine(Format(-12.75, spec, info));
            Console.WriteLine(Format(1f / 3f, spec, info));
        }
        Console.WriteLine(Format(-0.0f, "X4", info));
        Console.WriteLine(Format(1.5, "x0", info));
        Console.WriteLine(Format(double.Epsilon, "X", info));
        Console.WriteLine(Format(float.Epsilon, "x", info));
        Console.WriteLine(Format(double.MaxValue, "X1", info));
        Console.WriteLine(Format(float.NaN, "Q", info));
        Console.WriteLine(Format(double.PositiveInfinity, "b", info));
        var custom = (NumberFormatInfo)info.Clone();
        custom.PositiveSign = "plus";
        custom.NegativeSign = "minus";
        custom.NumberDecimalSeparator = "dot";
        Console.WriteLine(Format(-42.25, "x3", custom));
        Console.WriteLine(Format(0.25f, "X1", custom));
        Console.WriteLine($"{1d / 3:X}|{-3f:X4}|{-0.0:X}");
        if (args.Length > 0 && args[0] == "--sweep")
        {
            ulong seed = 345678;
            for (int i = 0; i < 256; ++i)
            {
                seed = unchecked(seed * 6364136223846793005UL + 1442695040888963407UL);
                var d = BitConverter.Int64BitsToDouble((long)seed);
                var f = BitConverter.Int32BitsToSingle((int)seed);
                foreach (var spec in new[] { "X", "x0", "X3", "R", "r4", "G17", "G1", "E9", "P1", "N", "0.### kg" })
                {
                    Console.WriteLine(Format(d, spec, info));
                    Console.WriteLine(Format(f, spec, info));
                }
            }
        }
    }
}
