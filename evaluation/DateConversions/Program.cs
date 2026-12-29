using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Box() => new DateTime(2024, 2, 29, 17, 6, 7);

    static void Check(bool condition, string text)
    {
        if (!condition) throw new InvalidOperationException(text);
    }

    static string? ConvertDate(object date, int route, IFormatProvider? provider) => route switch
    {
        0 => (string?)Convert.ChangeType(date, typeof(string), provider),
        1 => (string?)Convert.ChangeType(date, TypeCode.String, provider),
        2 => (string)((IConvertible)date).ToType(typeof(string), provider),
        3 => Convert.ToString((DateTime)date, provider),
        4 => Convert.ToString(date, provider),
        _ => throw new ArgumentOutOfRangeException(nameof(route))
    };

    static void CheckAll(object date, IFormatProvider? provider, string expected)
    {
        for (int route = 0; route < 5; ++route)
            Check(ConvertDate(date, route, provider) == expected, "conversion " + route);
    }

    static void CheckLazyFormat(object date, string name)
    {
        // The first conversion must see the same calendar as a later call,
        // even on a target with no native calendar service.
        for (int route = 0; route < 5; ++route)
        {
            var fresh = new CultureInfo(name, false);
            string? first = ConvertDate(date, route, fresh);
            var format = fresh.DateTimeFormat;
            Check(first == ConvertDate(date, route, fresh), "reading DateTimeFormat changed conversion");
            Check(first == ((DateTime)date).ToString(format), "inconsistent calendar");
            format.ShortDatePattern = "dd'!'MM'!'yyyy";
            Check(ConvertDate(date, route, fresh) == ((DateTime)date).ToString(format), "modified calendar");
        }
    }

    static void Main()
    {
        object date = Box();
        CheckLazyFormat(date, "en-US");
        CheckLazyFormat(date, "fr-FR");
        CheckLazyFormat(date, "zh-CN");
        var culture = new CultureInfo("fr-FR", false);
        var format = culture.DateTimeFormat;
        format.ShortDatePattern = "yyyy/MM/dd";
        format.LongTimePattern = "HH:mm:ss";
        format.DateSeparator = "~";
        format.TimeSeparator = "!";
        const string first = "2024~02~29 17!06!07";
        CheckAll(date, culture, first);
        format.ShortDatePattern = "dd/MM/yyyy";
        CheckAll(date, culture, "29~02~2024 17!06!07");
        var clone = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        clone.DateTimeFormat = new DateTimeFormatInfo
        {
            ShortDatePattern = "MM/dd/yyyy",
            LongTimePattern = "HH:mm:ss",
            DateSeparator = "-",
            TimeSeparator = "."
        };
        const string second = "02-29-2024 17.06.07";
        CheckAll(date, clone, second);
        culture.DateTimeFormat = clone.DateTimeFormat;
        CheckAll(date, culture, second);
        CheckAll(date, CultureInfo.InvariantCulture, "02/29/2024 17:06:07");
        Console.WriteLine("Date conversion cultures passed");

        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = culture;
            CheckAll(date, null, second);
            Check(Convert.ToString((DateTime)date) == second && Convert.ToString(date) == second, "implicit provider");
            Check(Convert.ChangeType(date, typeof(string)) is second, "implicit Type conversion");
            Check(Convert.ChangeType(date, TypeCode.String) is second, "implicit TypeCode conversion");
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
        Console.WriteLine("Date conversion current culture passed");

        format.ShortDatePattern = "yyyy/MM/dd";
        var provider = new Provider(format);
        for (int route = 0; route < 5; ++route)
        {
            Check(ConvertDate(date, route, provider) == first, "custom format " + route);
            Check(provider.Calls == route + 1, "provider count " + route);
        }
        provider.Error = new FormatException("provider");
        for (int route = 0; route < 5; ++route)
        {
            try
            {
                ConvertDate(date, route, provider);
                throw new InvalidOperationException("missing provider error " + route);
            }
            catch (FormatException ex)
            {
                Check(ReferenceEquals(ex, provider.Error), "replaced provider error");
            }
            Check(provider.Calls == 6 + route, "error count " + route);
        }
        Console.WriteLine("Date conversion provider passed");

        Check(ReferenceEquals(Convert.ChangeType(date, typeof(object), provider), date), "object Type");
        Check(ReferenceEquals(Convert.ChangeType(date, TypeCode.Object, provider), date), "object TypeCode");
        Check((DateTime)Convert.ChangeType(date, typeof(DateTime), provider)! == (DateTime)date, "date Type");
        Check((DateTime)Convert.ChangeType(date, TypeCode.DateTime, provider)! == (DateTime)date, "date TypeCode");
        Check((DateTime)((IConvertible)date).ToType(typeof(DateTime), provider) == (DateTime)date, "date ToType");
        Check(provider.Calls == 10, "identity conversions requested a format");
        Console.WriteLine("Date conversion identity passed");
    }

    sealed class Provider(DateTimeFormatInfo format) : IFormatProvider
    {
        public int Calls;
        public Exception? Error;
        public object? GetFormat(Type? type)
        {
            Check(type == typeof(DateTimeFormatInfo), "unexpected format type");
            ++Calls;
            if (Error != null) throw Error;
            return format;
        }
    }
}
