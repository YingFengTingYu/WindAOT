using System.Globalization;

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
    }

    static void CheckDefaults(CultureInfo culture, bool readOnly)
    {
        var calendar = culture.Calendar;
        var format = culture.DateTimeFormat;
        Check(calendar is GregorianCalendar && ReferenceEquals(calendar, culture.Calendar), "cached Gregorian calendar");
        Check(ReferenceEquals(format, culture.DateTimeFormat) && ReferenceEquals(calendar, format.Calendar), "default calendar link");
        Check(culture.IsReadOnly == readOnly && calendar.IsReadOnly == readOnly && format.IsReadOnly == readOnly, "default mutability");

        var first = culture.OptionalCalendars;
        var second = culture.OptionalCalendars;
        Check(first.Length == 1 && second.Length == 1 && first[0] is GregorianCalendar && !first[0].IsReadOnly, "optional calendar");
        Check(!ReferenceEquals(first, second) && !ReferenceEquals(first[0], second[0])
            && !ReferenceEquals(first[0], calendar), "fresh optional calendars");
    }

    static void CheckCopies(CultureInfo culture, bool linked)
    {
        var clone = (CultureInfo)culture.Clone();
        Check(!clone.IsReadOnly && !clone.Calendar.IsReadOnly && !clone.DateTimeFormat.IsReadOnly
            && !clone.DateTimeFormat.Calendar.IsReadOnly, "writable clone");
        Check(!ReferenceEquals(clone.Calendar, culture.Calendar) && !ReferenceEquals(clone.DateTimeFormat, culture.DateTimeFormat)
            && !ReferenceEquals(clone.DateTimeFormat.Calendar, culture.DateTimeFormat.Calendar), "independent clone");
        Check(ReferenceEquals(clone.Calendar, clone.DateTimeFormat.Calendar) == linked, "clone preserves calendar link");

        var frozen = CultureInfo.ReadOnly(culture);
        Check(ReferenceEquals(frozen, CultureInfo.ReadOnly(frozen)), "read-only identity");
        Check(frozen.IsReadOnly && frozen.Calendar.IsReadOnly && frozen.DateTimeFormat.IsReadOnly
            && frozen.DateTimeFormat.Calendar.IsReadOnly, "read-only calendars");
        if (culture.IsReadOnly)
        {
            Check(ReferenceEquals(culture, frozen), "already read-only");
            return;
        }

        // Once both properties are initialized, ReadOnly wraps their calendars separately.
        Check(!ReferenceEquals(frozen.Calendar, frozen.DateTimeFormat.Calendar)
            && !ReferenceEquals(culture.Calendar, frozen.Calendar)
            && !ReferenceEquals(culture.DateTimeFormat.Calendar, frozen.DateTimeFormat.Calendar), "separate read-only calendars");
        try { frozen.Calendar.TwoDigitYearMax = 2099; throw new Exception("read-only calendar changed"); }
        catch (InvalidOperationException) { }
        try { frozen.DateTimeFormat.Calendar = new GregorianCalendar(); throw new Exception("read-only format changed"); }
        catch (InvalidOperationException) { }
        Check(!culture.Calendar.IsReadOnly && !culture.DateTimeFormat.Calendar.IsReadOnly, "source remains writable");
    }

    static void CheckDates(Calendar calendar)
    {
        var leap = calendar.ToDateTime(2024, 2, 29, 0, 0, 0, 0);
        Check(calendar.IsLeapYear(2024) && !calendar.IsLeapYear(1900) && calendar.IsLeapYear(2000), "leap years");
        Check(calendar.GetDaysInMonth(2024, 2) == 29 && calendar.GetDayOfWeek(leap) == DayOfWeek.Thursday, "month grid");
        Check(calendar.AddMonths(new DateTime(2024, 1, 31), 1) == leap
            && calendar.AddDays(leap, 1) == new DateTime(2024, 3, 1), "month navigation");
        Check(calendar.GetWeekOfYear(leap, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday) == 9
            && calendar.GetWeekOfYear(new DateTime(2021, 1, 1), CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday) == 53,
            "week numbers");
    }

    static void CheckProvider(CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        IFormatProvider provider = culture;
        Check(ReferenceEquals(format, culture.GetFormat(typeof(DateTimeFormatInfo)))
            && ReferenceEquals(format, provider.GetFormat(typeof(DateTimeFormatInfo)))
            && ReferenceEquals(format, DateTimeFormatInfo.GetInstance(provider))
            && ReferenceEquals(format, DateTimeFormatInfo.GetInstance(format)), "provider format");
        Check(format.FirstDayOfWeek == DayOfWeek.Sunday && format.CalendarWeekRule == CalendarWeekRule.FirstDay
            && format.ShortDatePattern == "MM/dd/yyyy" && format.YearMonthPattern == "yyyy MMMM", "date grid defaults");
        Check(format.GetDayName(DayOfWeek.Friday) == "Friday" && format.GetMonthName(2) == "February"
            && format.AbbreviatedDayNames[0] == "Sun", "month and day names");
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            Check(ReferenceEquals(format, DateTimeFormatInfo.CurrentInfo)
                && ReferenceEquals(format, DateTimeFormatInfo.GetInstance(null)), "ambient format");
            var leap = new DateTime(2024, 2, 29);
            Check(leap.ToString(format.YearMonthPattern, format) == "2024 February"
                && leap.ToString(format.ShortDatePattern, format) == "02/29/2024", "formatted header and date");
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    static void CheckMutableFormat(CultureInfo culture)
    {
        var format = culture.DateTimeFormat;
        format.DateSeparator = "!";
        format.FirstDayOfWeek = DayOfWeek.Monday;
        format.ShortDatePattern = "yyyy/MM/dd";
        var days = format.DayNames;
        days[1] = "First workday";
        format.DayNames = days;
        Check(format.GetDayName(DayOfWeek.Monday) == "First workday"
            && CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(DayOfWeek.Monday) == "Monday", "isolated day names");
        format.SetAllDateTimePatterns(new[] { "yyyy/MM/dd", "MM-dd-yyyy" }, 'd');
        var patterns = format.GetAllDateTimePatterns('d');
        Check(patterns.Length == 2 && patterns[0] == "yyyy/MM/dd" && patterns[1] == "MM-dd-yyyy", "date patterns");
        culture.NumberFormat.NumberDecimalDigits = 4;
        culture.TextInfo.ListSeparator = "|";
        var copy = (CultureInfo)culture.Clone();
        var frozen = CultureInfo.ReadOnly(culture);
        format.DateSeparator = ".";
        culture.NumberFormat.NumberDecimalDigits = 3;
        culture.TextInfo.ListSeparator = ":";
        foreach (var item in new[] { copy, frozen })
        {
            Check(item.DateTimeFormat.DateSeparator == "!" && item.DateTimeFormat.FirstDayOfWeek == DayOfWeek.Monday
                && item.DateTimeFormat.ShortDatePattern == "yyyy/MM/dd", "retained date fields");
            Check(item.NumberFormat.NumberDecimalDigits == 4 && item.TextInfo.ListSeparator == "|"
                && item.NumberFormat.IsReadOnly == item.IsReadOnly && item.TextInfo.IsReadOnly == item.IsReadOnly,
                "independent culture fields");
        }
        try { culture.DateTimeFormat = null!; throw new Exception("null format accepted"); }
        catch (ArgumentNullException e) when (e.ParamName == "value") { }
        try { frozen.DateTimeFormat = format; throw new Exception("read-only culture changed"); }
        catch (InvalidOperationException) { }
    }

    static void Main()
    {
        var invariant = CultureInfo.InvariantCulture;
        CheckDefaults(invariant, true);
        var culture = new CultureInfo("");
        var formatFirst = culture.DateTimeFormat;
        CheckDefaults(culture, false);
        Check(!ReferenceEquals(culture.Calendar, invariant.Calendar) && ReferenceEquals(formatFirst.Calendar, culture.Calendar),
            "format-first initialization");
        var lazy = new CultureInfo("");
        _ = lazy.Calendar;
        CheckDefaults(CultureInfo.ReadOnly(lazy), true);
        Console.WriteLine("Culture calendar defaults passed");

        Check(ReferenceEquals(invariant.DateTimeFormat, DateTimeFormatInfo.InvariantInfo), "invariant format");
        CheckProvider(invariant);
        CheckProvider(culture);
        CheckMutableFormat(new CultureInfo(""));
        Console.WriteLine("Calendar providers and format fields passed");

        CheckCopies(invariant, true);
        CheckCopies(culture, true);
        var original = culture.Calendar;
        var format = new DateTimeFormatInfo();
        var replacement = new GregorianCalendar { TwoDigitYearMax = 2099 };
        format.Calendar = replacement;
        culture.DateTimeFormat = format;
        Check(ReferenceEquals(culture.DateTimeFormat, format) && ReferenceEquals(culture.DateTimeFormat.Calendar, replacement)
            && ReferenceEquals(culture.Calendar, original), "format replacement");
        CheckCopies(culture, false);
        var copy = (CultureInfo)culture.Clone();
        replacement.TwoDigitYearMax = 2199;
        Check(copy.DateTimeFormat.Calendar.TwoDigitYearMax == 2099, "cloned calendar state");
        Console.WriteLine("Culture calendar copies passed");

        CheckDates(invariant.Calendar);
        CheckDates(culture.DateTimeFormat.Calendar);
        Console.WriteLine("Gregorian calendar navigation passed");
    }
}
