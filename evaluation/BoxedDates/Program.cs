using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

// The only format calls here are through erased receivers. The compiler has
// to retain the applicable value-type bodies even without a direct reference.
static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Box() => new DateTime(2024, 2, 29, 17, 6, 7);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string? Text(object value) => value.ToString();

    static void Check(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException(text);
    }

    static void Main()
    {
        object box = Box();
        var format = new DateTimeFormatInfo
        {
            ShortDatePattern = "yyyy/MM/dd",
            LongTimePattern = "HH:mm:ss",
            DateSeparator = "~",
            TimeSeparator = "!"
        };
        const string expected = "2024~02~29 17!06!07";
        var previous = CultureInfo.CurrentCulture;
        try
        {
            var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
            culture.DateTimeFormat = format;
            CultureInfo.CurrentCulture = culture;
            Check(Text(box) == expected, "boxed Object.ToString");
            Check(string.Concat("[", box, "]") == "[" + expected + "]", "boxed concatenation");
            format.ShortDatePattern = "dd/MM/yyyy";
            Check(Text(box) == "29~02~2024 17!06!07", "changed pattern on existing box");
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Check(Text(box) == "02/29/2024 17:06:07", "changed culture on existing box");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
            format.ShortDatePattern = "yyyy/MM/dd";
        }
        Console.WriteLine("Boxed date current culture passed");
        Check(((IFormattable)box).ToString("G", format) == expected, "boxed string");
        Check(((IConvertible)box).ToString(format) == expected, "boxed conversion");
        Check(string.Format(format, "[{0:G}]", box) == "[" + expected + "]", "composite");
        Check(Convert.ToString(box, format) == expected, "object conversion");
        Console.WriteLine("Boxed date providers passed");

        Span<char> chars = stackalloc char[64];
        Span<byte> bytes = stackalloc byte[64];
        var provider = new Provider(format);
        Check(((ISpanFormattable)box).TryFormat(chars, out int written, "G", provider)
            && new string(chars[..written]) == expected && provider.Calls == 1, "character span");
        Check(((IUtf8SpanFormattable)box).TryFormat(bytes, out written, "G", provider)
            && Encoding.UTF8.GetString(bytes[..written]) == expected && provider.Calls == 2, "byte span");
        Check(!((IUtf8SpanFormattable)box).TryFormat(bytes[..3], out written, "G", format)
            && written == 0, "short span");
        format.DateSeparator = "日";
        Check(((IUtf8SpanFormattable)box).TryFormat(bytes, out written, "G", provider)
            && Encoding.UTF8.GetString(bytes[..written]) == "2024日02日29 17!06!07", "multibyte separator");
        Console.WriteLine("Boxed date spans passed");
    }

    sealed class Provider(DateTimeFormatInfo format) : IFormatProvider
    {
        public int Calls;
        public object? GetFormat(Type? type)
        {
            if (type != typeof(DateTimeFormatInfo)) return null;
            ++Calls;
            return format;
        }
    }
}
