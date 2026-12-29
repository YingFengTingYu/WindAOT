using System.Globalization;
using System.Text;

static class Program
{
    static void Show(CultureInfo culture)
    {
        var calendar = culture.IsReadOnly ? culture.DateTimeFormat.Calendar : culture.Calendar;
        var format = culture.DateTimeFormat;
        if (!ReferenceEquals(calendar, culture.Calendar) || !ReferenceEquals(calendar, format.Calendar)
            || !ReferenceEquals(format, culture.DateTimeFormat)
            || calendar.IsReadOnly != culture.IsReadOnly || format.IsReadOnly != culture.IsReadOnly)
            throw new Exception("Calendar ownership differs for " + culture.Name);

        var date = new DateTime(2026, 12, 29, 23, 8, 6);
        var options = culture.OptionalCalendars;
        var fresh = culture.OptionalCalendars;
        if (options.Length == 0 || options.Length != fresh.Length || ReferenceEquals(options[0], fresh[0])
            || ReferenceEquals(options[0], calendar) || options[0].IsReadOnly)
            throw new Exception("Invalid optional calendars for " + culture.Name);
        string text = date.ToString("G", culture);
        if (!DateTime.TryParse(text, culture, DateTimeStyles.None, out var parsed) || parsed != date
            || date.ToString("d", culture) != date.ToString(format.ShortDatePattern, format))
            throw new Exception("Date did not round-trip for " + culture.Name);
        // A redirected ANSI console can replace localized AM/PM markers.
        // Compare the original UTF-8 bytes even when both hosts do so.
        Console.Write(culture.Name + "|" + culture.UseUserOverride + "|" + culture.IsReadOnly
            + "|" + calendar.GetType().Name + "|" + calendar.GetYear(date)
            + "-" + calendar.GetMonth(date) + "-" + calendar.GetDayOfMonth(date)
            + "|" + Convert.ToHexString(Encoding.UTF8.GetBytes(text)));
        foreach (var option in options) Console.Write("|" + option.GetType().Name);
        Console.WriteLine();
    }

    static void Main()
    {
        Show(CultureInfo.InvariantCulture);
        foreach (var name in new[] { "ar-SA", "th-TH", "fa-IR", "en-US", "zh-CN", "ja-JP", "he-IL", "zh-TW", "ko-KR" })
        {
            CultureInfo first;
            try { first = new CultureInfo(name, false); }
            catch (CultureNotFoundException) { Console.WriteLine(name + "|CultureNotFoundException"); continue; }
            Show(first);
            Show(new CultureInfo(name, true));
            Show(CultureInfo.GetCultureInfo(name));
        }
        try { _ = new CultureInfo("en/US"); throw new Exception("Invalid name accepted"); }
        catch (CultureNotFoundException) { Console.WriteLine("en/US|CultureNotFoundException"); }
    }
}
