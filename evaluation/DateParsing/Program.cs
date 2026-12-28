using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Runtime.CompilerServices;

sealed class MonthProvider(DateTimeFormatInfo format) : IFormatProvider
{
    public int Calls;

    public object? GetFormat(Type? type)
    {
        if (type != typeof(DateTimeFormatInfo)) return null;
        Calls++;
        return format;
    }
}

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    static T ParseString<T>(string value, IFormatProvider provider) where T : IParsable<T> => T.Parse(value, provider);
    static T ParseSpan<T>(ReadOnlySpan<char> value, IFormatProvider provider) where T : ISpanParsable<T> => T.Parse(value, provider);
    static bool TryParseString<T>(string value, IFormatProvider provider, [MaybeNullWhen(false)] out T result) where T : IParsable<T>
        => T.TryParse(value, provider, out result);
    static bool TryParseSpan<T>(ReadOnlySpan<char> value, IFormatProvider provider, [MaybeNullWhen(false)] out T result) where T : ISpanParsable<T>
        => T.TryParse(value, provider, out result);

    // The time-span pattern lazily calls the internal numeric constructor
    // that accepts CultureData. Exercise the real CoreLib stack shape.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_FullTimeSpanPositivePattern")]
    static extern string PositivePattern(DateTimeFormatInfo info);

    static void Main()
    {
        var invariant = CultureInfo.InvariantCulture.DateTimeFormat;
        string positive = PositivePattern(invariant);
        Check(positive == "d':'h':'mm':'ss'.'FFFFFFF" && ReferenceEquals(positive, PositivePattern(invariant)),
            "cached decimal separator pattern");
        var format = new DateTimeFormatInfo { ShortDatePattern = "dd/MM/yyyy", DateSeparator = "!" };
        var months = format.MonthNames;
        months[1] = "Frost";
        format.MonthNames = months;
        var leap = new DateTime(2024, 2, 29);
        var date = new DateTime(2024, 2, 3);
        var provider = new MonthProvider(format);
        Check(DateTime.TryParse("03!02!2024", format, out var parsed) && parsed == date, "try parse date order");
        Check(DateTime.TryParse("29 Frost 2024", format, DateTimeStyles.None, out parsed) && parsed == leap, "try parse month");
        Check(DateTime.TryParseExact("29!02!2024", "dd/MM/yyyy", format, DateTimeStyles.None, out parsed) && parsed == leap, "try parse separator");
        Check(DateTime.TryParseExact("29 Frost 2024", "dd MMMM yyyy", format, DateTimeStyles.None, out parsed) && parsed == leap, "try parse exact month");
        Check(DateTime.Parse("03!02!2024", format) == date, "parse date order");
        Check(DateTime.ParseExact("29 Frost 2024", "dd MMMM yyyy", format) == leap, "parse exact month");
        Console.WriteLine("Date separators and month names passed");

        Check(DateTime.ParseExact("03!02!2024", "d", provider) == date && provider.Calls == 1, "custom provider");
        Check(DateTime.Parse("29 FROST 2024", provider, DateTimeStyles.None) == leap && provider.Calls == 2, "case-insensitive month");
        Check(DateTime.ParseExact(" 03!02!2024", "d", provider, DateTimeStyles.AllowLeadingWhite) == date, "allow whitespace");
        var culture = new CultureInfo("") { DateTimeFormat = format };
        Check(DateTime.Parse("03!02!2024", culture) == date, "culture");
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            Check(DateTime.Parse("03!02!2024") == date && DateTime.Parse("03!02!2024", null) == date, "current culture");
            Check(DateTime.TryParse("29 Frost 2024", out parsed) && parsed == leap
                && DateTime.TryParse("29 Frost 2024".AsSpan(), out parsed) && parsed == leap, "current month");
        }
        finally { CultureInfo.CurrentCulture = original; }
        Console.WriteLine("Custom, culture and ambient providers passed");

        var input = "[03!02!2024]".AsSpan(1, 10);
        var exact = "dd/MM/yyyy".AsSpan();
        var formats = new[] { "yyyy-MM-dd", "dd/MM/yyyy" };
        Check(DateTime.Parse(input, provider) == date
            && DateTime.Parse(input, provider, DateTimeStyles.None) == date, "span parse");
        Check(DateTime.TryParse(input, format, out parsed) && parsed == date
            && DateTime.TryParse(input, format, DateTimeStyles.None, out parsed) && parsed == date, "span try parse");
        Check(DateTime.ParseExact(input, exact, provider) == date
            && DateTime.TryParseExact(input, exact, format, DateTimeStyles.None, out parsed) && parsed == date, "span exact");
        Check(DateTime.ParseExact(input, formats, format, DateTimeStyles.None) == date
            && DateTime.TryParseExact(input, formats, format, DateTimeStyles.None, out parsed) && parsed == date, "span formats");
        Check(DateTime.ParseExact("03!02!2024", formats, format, DateTimeStyles.None) == date
            && DateTime.TryParseExact("03!02!2024", formats, format, DateTimeStyles.None, out parsed) && parsed == date, "string formats");
        Console.WriteLine("Span and multiple date formats passed");

        Check(ParseString<DateTime>("03!02!2024", provider) == date && ParseSpan<DateTime>(input, provider) == date,
            "generic parse");
        Check(TryParseString<DateTime>("03!02!2024", provider, out parsed) && parsed == date
            && TryParseSpan<DateTime>(input, provider, out parsed) && parsed == date, "generic try parse");
        var stamp = DateTime.ParseExact("2024-02-29T00:00:00.0000000Z", "O", format, DateTimeStyles.RoundtripKind);
        Check(stamp == leap && stamp.Kind == DateTimeKind.Utc, "UTC round trip");
        Console.WriteLine("Generic date parsing and UTC round trip passed");

        Check(!DateTime.TryParse("29 Frost 2023", provider, out parsed) && parsed == default, "invalid date");
        Check(!DateTime.TryParseExact("29 Frost 2024", "dd MMMM yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
            && parsed == default, "provider isolation");
        Check(!DateTime.TryParse(null, format, out parsed) && parsed == default, "null input");
        try { DateTime.Parse(null!, provider); throw new Exception("null input accepted"); }
        catch (ArgumentNullException e) when (e.ParamName == "s") { }
        try { DateTime.ParseExact("02!29!2023", "MM/dd/yyyy", provider); throw new Exception("invalid leap day accepted"); }
        catch (FormatException) { }
        try
        {
            DateTime.TryParse("03!02!2024", provider, DateTimeStyles.AssumeLocal | DateTimeStyles.AssumeUniversal, out parsed);
            throw new Exception("invalid styles accepted");
        }
        catch (ArgumentException e) when (e.ParamName == "styles") { }
        Console.WriteLine("Date parsing failures passed");
    }
}
