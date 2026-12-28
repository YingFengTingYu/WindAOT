using System.Globalization;
using System.Text;

static class Program
{
    static readonly CultureInfo Root = CultureInfo.InvariantCulture;

    static string Hex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));

    static void Describe(string operation, Func<CultureInfo> factory)
    {
        try
        {
            var culture = factory();
            Console.WriteLine($"{operation} [{culture.Name}] {culture.LCID} {culture.IsNeutralCulture} {culture.IsReadOnly} {culture.UseUserOverride}");
        }
        catch (CultureNotFoundException ex)
        {
            string id = ex.InvalidCultureId.HasValue ? ex.InvalidCultureId.Value.ToString(Root) : "-";
            Console.WriteLine($"{operation} unknown {ex.ParamName} [{ex.InvalidCultureName ?? "-"}] {id}");
        }
        catch (ArgumentOutOfRangeException ex) { Console.WriteLine($"{operation} range {ex.ParamName}"); }
        catch (ArgumentNullException ex) { Console.WriteLine($"{operation} null {ex.ParamName}"); }
    }

    static void Names()
    {
        foreach (string name in new[] { "", "und", "tr-TR", "eN-us", "zz-ZZ", "sr-Latn-RS", "en/US" })
        {
            Console.WriteLine("input [" + name + "]");
            Describe("new", () => new CultureInfo(name));
            Describe("get", () => CultureInfo.GetCultureInfo(name));
            Describe("only", () => CultureInfo.GetCultureInfo(name, true));
        }
        Describe("null", () => CultureInfo.GetCultureInfo(null!, true));
        foreach (int id in new[] { 127, 1033, 0, -1, 1048576 })
        {
            Console.WriteLine("lcid " + id);
            Describe("new", () => new CultureInfo(id));
            Describe("get", () => CultureInfo.GetCultureInfo(id));
        }
    }

    static void Compare(string a, string b, StringComparison mode)
    {
        var comparer = StringComparer.FromComparison(mode);
        bool equal = a.Equals(b, mode);
        Console.WriteLine($"{mode} {Math.Sign(string.Compare(a, b, mode))} {Math.Sign(comparer.Compare(a, b))} {equal} " +
            $"{comparer.Equals(a, b)} {(!equal || a.GetHashCode(mode) == b.GetHashCode(mode))} " +
            $"{(!equal || comparer.GetHashCode(a) == comparer.GetHashCode(b))}");
    }

    static void Defaults()
    {
        var thread = Thread.CurrentThread;
        Console.WriteLine($"initial {thread.CurrentCulture.Name.Length == 0} {thread.CurrentUICulture.Name.Length == 0}");
        Console.WriteLine($"defaults {CultureInfo.DefaultThreadCurrentCulture == null} {CultureInfo.DefaultThreadCurrentUICulture == null}");
        var copy = (CultureInfo)Root.Clone();
        copy.NumberFormat.NumberDecimalSeparator = "!";
        CultureInfo.DefaultThreadCurrentCulture = copy;
        CultureInfo.DefaultThreadCurrentUICulture = copy;
        Console.WriteLine($"default {1.5:F1} {ReferenceEquals(thread.CurrentUICulture, copy)}");
        thread.CurrentCulture = thread.CurrentUICulture = Root;
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = null;
        Console.WriteLine($"reset {1.5:F1} {Root.Name.Length} {Root.Calendar is GregorianCalendar}");
    }

    static void Main()
    {
        Defaults();
        Names();
        CultureInfo selected;
        try { selected = CultureInfo.GetCultureInfo("tr-TR"); }
        catch (CultureNotFoundException) { selected = Root; }
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = selected;
        Console.WriteLine($"current [{Thread.CurrentThread.CurrentCulture.Name}] [{Thread.CurrentThread.CurrentUICulture.Name}]");

        const string text = "iI\u0130\u0131\u00e4\u03a3\U00010400\U00010428";
        Console.WriteLine("upper " + Hex(text.ToUpper()));
        Console.WriteLine("lower " + Hex(text.ToLower()));
        Console.WriteLine("root " + Hex(text.ToUpperInvariant()) + " " + Hex(text.ToLowerInvariant()));
        Compare("I", "\u0131", StringComparison.CurrentCultureIgnoreCase);
        Compare("\u00e4", "a\u0308", StringComparison.CurrentCulture);
        Compare("a\0b", "ab", StringComparison.InvariantCulture);
        Compare("a-b", "ab", StringComparison.CurrentCulture);
        Compare("\u00e4", "\u00c4", StringComparison.InvariantCultureIgnoreCase);
        Compare("\U00010400", "\U00010428", StringComparison.OrdinalIgnoreCase);
        Compare("a", "B", StringComparison.Ordinal);

        var date = new DateTime(2024, 2, 29);
        Console.WriteLine("date " + Hex(date.ToString("d")) + " " + Hex(date.ToString("D")));
        Console.WriteLine("number " + Hex((-1234.5m).ToString("N1")));
        Console.WriteLine($"calendar {selected.Calendar is GregorianCalendar} {selected.Calendar.GetDaysInMonth(2024, 2)}");
        Console.WriteLine(DateTime.TryParse("02/29/2024", selected, DateTimeStyles.None, out var parsed) && parsed == date);
        Console.WriteLine(decimal.TryParse("1,234.50", NumberStyles.Number, selected, out var number) && number == 1234.5m);
    }
}
