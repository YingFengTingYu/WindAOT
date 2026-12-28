using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_FullTimeSpanPositivePattern")]
    static extern string PositivePattern(DateTimeFormatInfo format);

    static void Check(CultureInfo culture, DateTime date)
    {
        var format = culture.DateTimeFormat;
        string shortDate = date.ToString("d", culture);
        if (!ReferenceEquals(format, culture.DateTimeFormat) || !ReferenceEquals(format.Calendar, culture.Calendar))
            throw new Exception("Uncached culture calendar.");
        if (!DateTime.TryParseExact(shortDate, "d", culture, DateTimeStyles.None, out var parsed) || parsed != date.Date)
            throw new Exception("Short date did not round-trip.");
        Console.WriteLine(culture.Name + "|" + (culture.UseUserOverride ? "yes" : "no") + "|" + shortDate
            + "|" + date.ToString("D", culture) + "|" + date.ToString("g", format)
            + "|" + format.MonthDayPattern + "|" + format.YearMonthPattern
            + "|" + format.DateSeparator + "|" + format.TimeSeparator
            + "|" + format.GetAbbreviatedDayName(DayOfWeek.Monday) + "|" + format.GetMonthName(1)
            + "|" + PositivePattern(format));
    }

    static void Main()
    {
        var date = new DateTime(2027, 1, 15, 17, 5, 3);
        Check(CultureInfo.InvariantCulture, date);
        var original = CultureInfo.CurrentCulture;
        if (original.Name.Length != 0 && original.Calendar is GregorianCalendar) Check(original, date);
        foreach (string name in new[] { "zh-CN", "en-US", "de-DE", "en-GB", "ja-JP", "fr-FR" })
        {
            var mutable = new CultureInfo(name);
            var cached = CultureInfo.GetCultureInfo(name);
            Check(mutable, date);
            Check(new CultureInfo(name, false), date);
            Check(cached, date);
            var clone = (CultureInfo)mutable.Clone();
            clone.DateTimeFormat.ShortDatePattern = "yyyy/MM/dd";
            clone.DateTimeFormat.DateSeparator = "!";
            if (date.ToString("d", clone) != "2027!01!15" || date.ToString("d", cached) == "2027!01!15")
                throw new Exception("Mutable clone escaped into the culture cache.");
            try
            {
                CultureInfo.CurrentCulture = mutable;
                var day = date.ToString("d", mutable);
                if (date.ToString("d", null) != day || date.ToString("d") != day || date.ToShortDateString() != day
                    || date.ToLongDateString() != date.ToString("D", mutable)
                    || date.ToShortTimeString() != date.ToString("t", mutable)
                    || date.ToLongTimeString() != date.ToString("T", mutable)
                    || date.ToString() != date.ToString("G", mutable)
                    || date.GetDateTimeFormats('d')[0] != day
                    || date.GetDateTimeFormats('d', mutable)[0] != day
                    || date.GetDateTimeFormats().Length != date.GetDateTimeFormats(mutable).Length
                    || !ReferenceEquals(DateTimeFormatInfo.CurrentInfo, mutable.DateTimeFormat))
                    throw new Exception("Explicit CurrentCulture was ignored.");
            }
            finally { CultureInfo.CurrentCulture = original; }
        }
        Check(CultureInfo.InvariantCulture, date);
    }
}
