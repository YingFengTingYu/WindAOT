using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

static class Program
{
    private static readonly NumberFormatInfo Symbols = new()
    {
        NumberDecimalSeparator = "点",
        PositiveSign = "正",
        NegativeSign = "负",
        NaNSymbol = "非数",
        PositiveInfinitySymbol = "无穷",
        NegativeInfinitySymbol = "负无穷"
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SingleChars(float x, Span<char> dst, out int n, ReadOnlySpan<char> fmt, IFormatProvider? info)
        => x.TryFormat(dst, out n, fmt, info);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DoubleChars(double x, Span<char> dst, out int n, ReadOnlySpan<char> fmt, IFormatProvider? info)
        => x.TryFormat(dst, out n, fmt, info);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool SingleBytes(float x, Span<byte> dst, out int n, ReadOnlySpan<char> fmt, IFormatProvider? info)
        => x.TryFormat(dst, out n, fmt, info);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool DoubleBytes(double x, Span<byte> dst, out int n, ReadOnlySpan<char> fmt, IFormatProvider? info)
        => x.TryFormat(dst, out n, fmt, info);

    private static void Check(double value, string format, bool single)
    {
        Span<char> chars = stackalloc char[96];
        Span<byte> bytes = stackalloc byte[128];
        chars.Fill('!');
        bytes.Fill(0xCD);
        var fmt = format.AsSpan(1, format.Length - 2);
        int n, b;
        bool cOK = single ? SingleChars((float)value, chars[1..], out n, fmt, Symbols)
            : DoubleChars(value, chars[1..], out n, fmt, Symbols);
        bool bOK = single ? SingleBytes((float)value, bytes[1..], out b, fmt, Symbols)
            : DoubleBytes(value, bytes[1..], out b, fmt, Symbols);
        if (!cOK || !bOK || n == 0 || b == 0 || chars[0] != '!' || bytes[0] != 0xCD ||
            chars[n + 1] != '!' || bytes[b + 1] != 0xCD ||
            new string(chars.Slice(1, n)) != Encoding.UTF8.GetString(bytes.Slice(1, b)))
            throw new InvalidOperationException("destination");
        Console.WriteLine(Convert.ToHexString(bytes.Slice(1, b)));
        chars.Fill('!');
        bytes.Fill(0xCD);
        int written;
        cOK = single ? SingleChars((float)value, chars[..(n - 1)], out written, fmt, Symbols)
            : DoubleChars(value, chars[..(n - 1)], out written, fmt, Symbols);
        if (cOK || written != 0 || chars[0] != '!') throw new InvalidOperationException("short chars");
        bOK = single ? SingleBytes((float)value, bytes[..(b - 1)], out written, fmt, Symbols)
            : DoubleBytes(value, bytes[..(b - 1)], out written, fmt, Symbols);
        if (bOK || written != 0 || bytes[0] != 0xCD) throw new InvalidOperationException("short bytes");
    }

    private sealed class Provider : IFormatProvider
    {
        public double Value = -42.25;
        public int Calls;
        public object? GetFormat(Type? type)
        {
            Value = 1000;
            Calls++;
            return type == typeof(NumberFormatInfo) ? Symbols : null;
        }
    }

    private static void Receiver()
    {
        var provider = new Provider();
        Span<byte> bytes = stackalloc byte[32];
        if (!provider.Value.TryFormat(bytes, out int n, "x3", provider) ||
            provider.Calls != 1 || provider.Value != 1000)
            throw new InvalidOperationException("provider");
        Console.WriteLine(Convert.ToHexString(bytes[..n]));
        var text = new Provider();
        if (text.Value.ToString("x3", text) != Encoding.UTF8.GetString(bytes[..n])
            || text.Calls != 1 || text.Value != 1000)
            throw new InvalidOperationException("formatted receiver");
        var plain = new Provider();
        if (plain.Value.ToString(plain) != (-42.25).ToString(Symbols)
            || plain.Calls != 1 || plain.Value != 1000)
            throw new InvalidOperationException("default receiver");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Run(int count)
    {
        Span<char> chars = stackalloc char[64];
        Span<byte> bytes = stackalloc byte[64];
        int sum = 0;
        var provider = NumberFormatInfo.InvariantInfo;
        for (int i = 0; i < count; i++)
        {
            if (!SingleChars(i + 0.25f, chars, out int a, "F2", provider) ||
                !DoubleChars(i + 0.5, chars, out int b, "X", provider) ||
                !SingleBytes(i + 0.25f, bytes, out int c, "F2", provider) ||
                !DoubleBytes(i + 0.5, bytes, out int d, "X", provider))
                throw new InvalidOperationException("format");
            sum += a + b + c + d;
        }
        return sum;
    }

    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        if (args.Length == 1 && args[0] == "--alloc")
        {
            Run(128);
            long start = GC.GetAllocatedBytesForCurrentThread();
            int sum = Run(4096);
            long delta = GC.GetAllocatedBytesForCurrentThread() - start;
            Console.WriteLine(sum);
            Console.WriteLine(delta);
            return;
        }
        foreach (bool single in new[] { false, true })
        {
            Check(-12.75, "[F2]", single);
            Check(1.5, "[x0]", single);
            Check(-0.25, "[X2]", single);
            Check(-0.0, "[G]", single);
            Check(1.0 / 3, "[]", single);
            Check(double.NaN, "[Q]", single);
            Check(double.NegativeInfinity, "[X]", single);
            Check(double.PositiveInfinity, "[P1]", single);
        }
        Receiver();
        try { SingleChars(1, Span<char>.Empty, out _, "q", null); Console.WriteLine("accepted"); }
        catch (FormatException e) { Console.WriteLine(e.Message); }
        try { DoubleBytes(1, Span<byte>.Empty, out _, "Q1000000000", Symbols); Console.WriteLine("accepted"); }
        catch (FormatException e) { Console.WriteLine(e.Message); }
        Console.WriteLine(Run(64));
    }
}
