using System.Globalization;
using System.Text;

static class Program
{
    private static void Require(bool condition, string label)
    {
        if (!condition)
            throw new InvalidOperationException(label);
    }

    private static void CheckText(CultureInfo culture, bool invariant)
    {
        CompareInfo info = culture.CompareInfo;
        // TextInfo.Icu uses this comparison to select the casing table.
        // Android ICU data can omit the tailoring text used by the .NET
        // IgnoreCase collator even though the binary locale data is present.
        bool turkish = info.Compare("\u0131", "I", CompareOptions.IgnoreCase) == 0;
        const CompareOptions secondary = CompareOptions.IgnoreCase | CompareOptions.IgnoreKanaType | CompareOptions.IgnoreWidth;
        Require((info.Compare("\u0131", "I", secondary) == 0) == !invariant
            && (info.Compare("i", "I", secondary) == 0) == invariant, "Turkish secondary collation");
        string upper = turkish ? "\u0130" : "I";
        string lower = turkish ? "\u0131" : "i";
        Require("i".ToUpper(culture) == upper && "I".ToLower(culture) == lower, "Turkish casing");
        Require("i".ToUpperInvariant() == "I" && "I".ToLowerInvariant() == "i", "invariant casing");
        Console.WriteLine("case=" + upper + lower);

        var comparer = StringComparer.Create(culture, true);
        Require(comparer.Equals("i", upper) && comparer.Equals("I", "i") == !turkish, "case comparison");
        Require(info.Compare("I", lower, CompareOptions.IgnoreCase) == 0, "culture comparison");
        Require(comparer.GetHashCode("i") == comparer.GetHashCode(upper)
            && info.GetHashCode("I", CompareOptions.IgnoreCase) == info.GetHashCode(lower, CompareOptions.IgnoreCase),
            "equivalent strings must hash equally");
        Console.WriteLine("compare+hash=ok");

        const string composed = "\u00e9", decomposed = "e\u0301";
        Require(decomposed.IsNormalized(NormalizationForm.FormC) == invariant, "NFC status");
        Require(decomposed.Normalize() == (invariant ? decomposed : composed), "NFC");
        Require(composed.Normalize(NormalizationForm.FormD) == (invariant ? composed : decomposed), "NFD");
        try
        {
            _ = composed.Normalize((NormalizationForm)42);
            throw new InvalidOperationException("invalid normalization form");
        }
        catch (ArgumentException ex) { Require(ex.ParamName == "normalizationForm", "form argument"); }

        ReadOnlySpan<char> source = decomposed.AsSpan();
        string expected = invariant ? decomposed : composed;
        Require(source.IsNormalized() == invariant && source.GetNormalizedLength() == expected.Length, "span length");
        Span<char> destination = stackalloc char[2];
        Require(source.TryNormalize(destination, out int written)
            && written == expected.Length && destination[..written].SequenceEqual(expected), "span NFC");
        Require(source.TryNormalize(destination[..1], out written) == !invariant
            && written == (invariant ? 0 : 1), "span capacity");

        // Build the unpaired surrogate at runtime so no text encoder can replace it.
        string malformed = new string('\ud800', 1);
        try
        {
            string result = malformed.Normalize();
            Require(invariant && result == malformed, "malformed string accepted");
        }
        catch (ArgumentException) { Require(!invariant, "malformed string rejected"); }
        try
        {
            int length = malformed.AsSpan().GetNormalizedLength();
            Require(invariant && length == malformed.Length, "malformed span accepted");
        }
        catch (ArgumentException) { Require(!invariant, "malformed span rejected"); }
        Console.WriteLine(invariant ? "normalization=unchanged" : "normalization=NFC+NFD");
    }

    private static void CheckFormats(CultureInfo culture, bool invariant)
    {
        string number = 1234.5.ToString("N1", culture);
        NumberFormatInfo format = culture.NumberFormat;
        Require(number == "1" + format.NumberGroupSeparator + "234" + format.NumberDecimalSeparator + "5"
            && (format.NumberDecimalSeparator == ".") == invariant, "number format");
        Require(double.Parse(number, NumberStyles.Number, culture) == 1234.5, "number parse");
        Console.WriteLine("number=" + number);

        var leap = new DateTime(2024, 2, 29);
        const string pattern = "dd MMMM yyyy";
        string date = leap.ToString(pattern, culture);
        string month = culture.DateTimeFormat.GetMonthName(2);
        Require(date == "29 " + month + " 2024"
            && (month == CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(2)) == invariant, "localized month");
        Require(DateTime.ParseExact(date, pattern, culture) == leap, "date parse");
        try
        {
            _ = DateTime.ParseExact("2023-02-29", "yyyy-MM-dd", culture);
            throw new InvalidOperationException("invalid leap day");
        }
        catch (FormatException) { }
        Console.WriteLine("date=" + date);

        Calendar calendar = culture.Calendar;
        Require(calendar is GregorianCalendar && calendar.GetDaysInMonth(2024, 2) == 29
            && calendar.IsLeapDay(2024, 2, 29) && calendar.GetDayOfMonth(leap) == 29, "calendar");
        Console.WriteLine("calendar=leap-day");
    }

    private static void CheckThread(CultureInfo parent)
    {
        CultureInfo saved = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = parent;
            bool passed = false;
            var worker = new Thread(() =>
            {
                var local = (CultureInfo)CultureInfo.InvariantCulture.Clone();
                local.NumberFormat.NumberDecimalSeparator = "!";
                CultureInfo.CurrentCulture = local;
                passed = 1.5.ToString("F1") == "1!5" && "i".ToUpper() == "I";
            });
            worker.Start();
            Require(worker.Join(30000) && passed, "worker culture");
            Require(ReferenceEquals(CultureInfo.CurrentCulture, parent)
                && "i".ToUpper() == "i".ToUpper(parent) && 1.5.ToString("F1") == 1.5.ToString("F1", parent),
                "parent culture");
        }
        finally { CultureInfo.CurrentCulture = saved; }
        Console.WriteLine("thread=isolated");
    }

    private static void Main(string[] args)
    {
        Require(args.Length == 0 || (args.Length == 1 && args[0] is "full" or "invariant"), "expected full or invariant");
        bool invariant = args.Length == 1 && args[0] == "invariant";
        CultureInfo text = CultureInfo.InvariantCulture;
        CultureInfo formats = CultureInfo.InvariantCulture;
        if (invariant)
        {
            // Invariant mode defaults to PredefinedCulturesOnly=true.
            try
            {
                _ = new CultureInfo("tr-TR", false);
                throw new InvalidOperationException("unexpected named culture");
            }
            catch (CultureNotFoundException ex) { Require(ex.InvalidCultureName == "tr-TR", "invalid culture name"); }
        }
        else
        {
            text = new CultureInfo("tr-TR", false);
            formats = new CultureInfo("de-DE", false);
        }

        Console.WriteLine(invariant ? "mode=invariant" : "mode=full");
        CheckText(text, invariant);
        CheckFormats(formats, invariant);
        CheckThread(text);
        Console.WriteLine("AndroidGlobalization: OK");
    }
}
