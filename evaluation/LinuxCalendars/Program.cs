using System.Globalization;

static class Program
{
    static void Check(CultureInfo culture, string expected, int year, int month, int day, bool cached)
    {
        // Exercise both lazy initialization orders, including the calendar-only entry.
        var calendar = cached ? culture.DateTimeFormat.Calendar : culture.Calendar;
        var format = culture.DateTimeFormat;
        if (!ReferenceEquals(calendar, culture.Calendar) || !ReferenceEquals(calendar, format.Calendar)
            || !ReferenceEquals(format, culture.DateTimeFormat) || calendar.GetType().Name != expected
            || culture.IsReadOnly != cached || calendar.IsReadOnly != cached || format.IsReadOnly != cached)
            throw new Exception("Wrong default calendar or cache for " + culture.Name);

        var date = new DateTime(2026, 12, 29, 23, 8, 6);
        if (calendar.GetYear(date) != year || calendar.GetMonth(date) != month || calendar.GetDayOfMonth(date) != day)
            throw new Exception("Wrong calendar date for " + culture.Name);
        string text = date.ToString("G", culture);
        if (!DateTime.TryParse(text, culture, DateTimeStyles.None, out var parsed) || parsed != date
            || date.ToString("d", culture) != date.ToString(format.ShortDatePattern, format))
            throw new Exception("Date failed to round-trip for " + culture.Name);

        var options = culture.OptionalCalendars;
        var fresh = culture.OptionalCalendars;
        if (options.Length == 0 || options.Length != fresh.Length || options[0].GetType() != calendar.GetType()
            || ReferenceEquals(options[0], calendar) || ReferenceEquals(options[0], fresh[0]) || options[0].IsReadOnly)
            throw new Exception("Wrong calendar options for " + culture.Name);
        Console.Write(culture.Name + "|" + calendar.GetType().Name + "|" + text);
        foreach (var option in options) Console.Write("|" + option.GetType().Name);
        Console.WriteLine();
    }

    static void Test(string name, string expected, int year, int month, int day)
    {
        Check(new CultureInfo(name, false), expected, year, month, day, false);
        Check(CultureInfo.GetCultureInfo(name), expected, year, month, day, true);
    }

    static void Main()
    {
        Test("ar-SA", "UmAlQuraCalendar", 1448, 7, 20);
        Test("th-TH", "ThaiBuddhistCalendar", 2569, 12, 29);
        Test("fa-IR", "PersianCalendar", 1405, 10, 8);
        Test("en-US", "GregorianCalendar", 2026, 12, 29);
    }
}
