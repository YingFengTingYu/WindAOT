using System;
using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string? Text(object value) => value.ToString();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Format<T>(T value, string? spec, IFormatProvider provider) where T : struct, IFormattable =>
        value.ToString(spec, provider);

    static void Verify(bool expected)
    {
        if (!expected) throw new InvalidOperationException("Unexpected calendar text");
    }

    static void Invalid(IFormattable value, string spec)
    {
        try { value.ToString(spec, null); }
        catch (FormatException) { return; }
        throw new InvalidOperationException("Missing FormatException");
    }

    static void Main()
    {
        var day = new DateOnly(2024, 2, 29);
        var clock = new TimeOnly(23, 6, 7);
        var stamp = new DateTimeOffset(2024, 2, 29, 23, 6, 7, TimeSpan.FromMinutes(-210));
        object d = day, t = clock, s = stamp;
        var invariant = CultureInfo.InvariantCulture;
        var culture = (CultureInfo)invariant.Clone();
        var info = culture.DateTimeFormat;
        info.ShortDatePattern = "dd/MM/yyyy";
        info.LongTimePattern = "HH:mm:ss";
        info.ShortTimePattern = "HH:mm";
        info.DateSeparator = "~";
        info.TimeSeparator = "!";
        CultureInfo.CurrentCulture = culture;

        Verify(day.ToString() == "29~02~2024" && Text(d) == day.ToString());
        Verify(clock.ToString() == "23!06" && Text(t) == clock.ToString());
        Verify(stamp.ToString() == "29~02~2024 23!06!07 -03:30" && Text(s) == stamp.ToString());
        Verify($"{day} {clock} {stamp}" == "29~02~2024 23!06 29~02~2024 23!06!07 -03:30");
        Verify(day.ToString("O") == "2024-02-29" && clock.ToString("R") == "23:06:07");
        Verify(stamp.ToString("O") == "2024-02-29T23:06:07.0000000-03:30");
        Verify(Format(day, null, invariant) == "02/29/2024");
        Verify(Format(clock, "T", invariant) == "23:06:07");
        Verify(Format(stamp, "u", invariant) == "2024-03-01 02:36:07Z");
        Invalid(day, "t");
        Invalid(clock, "d");
        Invalid(stamp, "Q");

        CultureInfo.CurrentCulture = invariant;
        info.ShortDatePattern = "yyyy/MM/dd";
        info.ShortTimePattern = "mm:ss";
        GC.Collect();
        Verify(Text(d) == "02/29/2024" && Text(t) == "23:06");
        Verify(Text(s) == "02/29/2024 23:06:07 -03:30");
        Verify(day.ToString(info) == "2024~02~29" && clock.ToString(info) == "06!07");
        Verify(stamp.ToString(info) == "2024~02~29 23!06!07 -03:30");
        Verify(string.Format(info, "{0} {1} {2}", d, t, s) == "2024~02~29 06!07 2024~02~29 23!06!07 -03:30");
        Console.WriteLine("Calendar formats passed");
    }
}
