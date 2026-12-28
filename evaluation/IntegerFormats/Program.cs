using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

static class Program
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Print<T>(T value, string format, IFormatProvider provider)
        where T : ISpanFormattable, IUtf8SpanFormattable
    {
        Span<char> chars = stackalloc char[128];
        Span<byte> bytes = stackalloc byte[256];
        string expected = value.ToString(format, provider);
        if (!value.TryFormat(chars, out int n, format, provider) || new string(chars[..n]) != expected)
            throw new InvalidOperationException("UTF16 " + format);
        if (!value.TryFormat(bytes, out int b, format, provider) || Encoding.UTF8.GetString(bytes[..b]) != expected)
            throw new InvalidOperationException("UTF8 " + format);
        if (expected.Length > 1 &&
            (value.TryFormat(chars[..1], out n, format, provider) || n != 0 ||
             value.TryFormat(bytes[..1], out b, format, provider) || b != 0))
            throw new InvalidOperationException("capacity");
        ISpanFormattable boxed = value;
        if (boxed.ToString(format, provider) != expected ||
            !boxed.TryFormat(chars, out n, format, provider) || new string(chars[..n]) != expected)
            throw new InvalidOperationException("boxed " + format);
        Console.WriteLine(expected);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Reject(Func<string> action)
    {
        try { Console.WriteLine("unexpected " + action()); }
        catch (FormatException e) { Console.WriteLine(e.Message); }
    }

    private static void RejectTry<T>(T value) where T : ISpanFormattable, IUtf8SpanFormattable
    {
        try
        {
            value.TryFormat(Span<char>.Empty, out _, "Q5", Inv);
            Console.WriteLine("unexpected char");
        }
        catch (FormatException) { Console.WriteLine("invalid char"); }
        try
        {
            value.TryFormat(Span<byte>.Empty, out _, "q", Inv);
            Console.WriteLine("unexpected byte");
        }
        catch (FormatException) { Console.WriteLine("invalid byte"); }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = Inv;
        CultureInfo.CurrentUICulture = Inv;
        Reject(() => $"{42:Q}");
        Reject(() => 42.ToString("Q"));
        Reject(() => 42u.ToString("q04", Inv));
        Reject(() => (-42L).ToString("L0", Inv));
        Reject(() => 42UL.ToString("A"));
        Reject(() => ((IFormattable)(byte)7).ToString("Z", Inv));
        Reject(() => ((short)-42).ToString("q\0x", Inv));
        Reject(() => 3.ToString("Q1000000000#"));
        RejectTry(-3);
        RejectTry(4UL);
        var nfi = (NumberFormatInfo)Inv.NumberFormat.Clone();
        nfi.NegativeSign = "minus";
        nfi.PositiveSign = "plus";
        nfi.NumberDecimalSeparator = "--";
        nfi.NumberGroupSeparator = "_";
        Print((sbyte)-2, "X", Inv);
        Print((short)-2, "b", Inv);
        Print((byte)255, "B12", Inv);
        Print((ushort)65534, "x8", Inv);
        Print(-42, "D0000000000006", nfi);
        Print(-12, "R", nfi);
        Print(12345u, "r2", nfi);
        Print(125L, "R2", Inv);
        Print(ulong.MaxValue, "R20", Inv);
        Print(long.MinValue, "G19", Inv);
        Print(ulong.MaxValue, "P1", Inv);
        Print(ulong.MaxValue, "E19", Inv);
        Print(-123456, "N2", nfi);
        Print(-45, "Q0 kg", Inv);
        Print(42L, "'Q'000", Inv);
        Print(-55, "0;[0];zero", Inv);
        Print(0, "0;[0];zero", Inv);
        Print(42, "F\0discard", Inv);
        Print(42, "\0Q", Inv);
        Console.WriteLine($"{(sbyte)-1:X}|{(short)-1:B}|{12345:R2}|{42:Q0 kg}");
    }
}
