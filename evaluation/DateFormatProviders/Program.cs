using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

var date = new DateTime(2024, 2, 29, 17, 6, 7, DateTimeKind.Utc).AddTicks(1234567);
var info = new DateTimeFormatInfo
{
    DateSeparator = "·",
    TimeSeparator = "!",
    ShortDatePattern = "dd/MM/yyyy",
    LongTimePattern = "hh:mm:ss tt",
    PMDesignator = "夜",
    LongDatePattern = "dddd d MMMM yyyy",
};
string[] months = info.MonthGenitiveNames;
months[1] = "février";
info.MonthGenitiveNames = months;
string[] days = info.DayNames;
days[(int)DayOfWeek.Thursday] = "Thu*";
info.DayNames = days;
var provider = new Provider(info);
Console.WriteLine(date.ToString(info));
Console.WriteLine(date.ToString("D", info));
Console.WriteLine(date.ToString("yyyy/MM/dd HH:mm:ss.fffffff", provider));
Console.WriteLine(date.ToString("O", provider));
Console.WriteLine(date.ToString("R", provider));
Console.WriteLine(date.ToString("s", CultureInfo.InvariantCulture));
Console.WriteLine(date.ToString("G", CultureInfo.InvariantCulture));
Span<char> chars = stackalloc char[128];
Span<byte> bytes = stackalloc byte[128];
const string format = "dddd d MMMM yyyy hh:mm:ss tt";
Console.WriteLine(date.TryFormat(chars, out int n, format, provider));
Console.WriteLine(n);
Console.WriteLine(new string(chars[..n]));
Console.WriteLine(date.TryFormat(bytes, out n, format, provider));
Console.WriteLine(n);
Console.WriteLine(Encoding.UTF8.GetString(bytes[..n]));
Console.WriteLine(date.TryFormat(chars[..2], out n, "D", info));
Console.WriteLine(n);
Console.WriteLine(date.TryFormat(bytes[..2], out n, "D", info));
Console.WriteLine(n);
Console.WriteLine(provider.Calls);
try { Console.WriteLine(date.ToString("Q", provider)); }
catch (FormatException) { Console.WriteLine("FormatException"); }

Console.WriteLine(Constrained(date, provider));
Console.WriteLine(ConstrainedSpan(date, chars, provider));
Console.WriteLine(ConstrainedUtf8(date, bytes, provider));
Func<string?, IFormatProvider?, string> formatDate = date.ToString;
Console.WriteLine(formatDate("G", provider));
var general = date.ToString("G", provider);
if (string.Create(provider, $"{date:G}") != general || Convert.ToString(date, info) != general ||
    Convert.ToString((object)date, provider) != general)
    throw new InvalidOperationException("date conversion and interpolation");
Console.WriteLine("Provider conversion and interpolation passed");
var previous = CultureInfo.CurrentCulture;
try
{
    var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
    culture.DateTimeFormat = info;
    CultureInfo.CurrentCulture = culture;
    Console.WriteLine(date.ToString("G", null));
    Console.WriteLine(date.ToString(culture));
    info.DateSeparator = "~";
    info.PMDesignator = "вечер";
    Console.WriteLine(ConstrainedUtf8(date, bytes, provider));
}
finally { CultureInfo.CurrentCulture = previous; }

[MethodImpl(MethodImplOptions.NoInlining)]
static string Constrained<T>(T value, IFormatProvider provider) where T : IFormattable =>
    value.ToString("G", provider);

[MethodImpl(MethodImplOptions.NoInlining)]
static string ConstrainedSpan<T>(T value, Span<char> dest, IFormatProvider provider) where T : ISpanFormattable =>
    value.TryFormat(dest, out int n, "G", provider) ? new string(dest[..n]) : throw new Exception("char buffer");

[MethodImpl(MethodImplOptions.NoInlining)]
static string ConstrainedUtf8<T>(T value, Span<byte> dest, IFormatProvider provider) where T : IUtf8SpanFormattable =>
    value.TryFormat(dest, out int n, "G", provider) ? Encoding.UTF8.GetString(dest[..n]) : throw new Exception("UTF-8 buffer");

sealed class Provider(DateTimeFormatInfo info) : IFormatProvider
{
    public int Calls;
    public object? GetFormat(Type? type)
    {
        if (type != typeof(DateTimeFormatInfo))
            return null;
        Calls++;
        return info;
    }
}
