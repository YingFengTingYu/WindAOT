using System.Globalization;
using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Test(string name, string alternate)
    {
        var pair = CultureInfo.GetCultureInfo(name, alternate);
        var ordinary = CultureInfo.GetCultureInfo(name);
        var secondary = CultureInfo.GetCultureInfo(alternate);
        GC.Collect();
        Console.WriteLine(pair.Name);
        Console.WriteLine(pair.TextInfo.CultureName);
        Console.WriteLine(pair.CompareInfo.Name);
        Console.WriteLine(pair.NumberFormat.NumberDecimalSeparator);
        Console.WriteLine(pair.IsReadOnly);
        Console.WriteLine(pair.TextInfo.IsReadOnly);
        Console.WriteLine(pair.UseUserOverride);
        Console.WriteLine(pair.Equals(ordinary));
        Console.WriteLine(ReferenceEquals(pair, ordinary));
        Console.WriteLine(ReferenceEquals(pair.TextInfo, secondary.TextInfo));
        Console.WriteLine(ReferenceEquals(pair.CompareInfo, secondary.CompareInfo));
        Console.WriteLine(ReferenceEquals(pair, CultureInfo.GetCultureInfo(name, alternate)));
        var copy = (CultureInfo)pair.Clone();
        GC.Collect();
        Console.WriteLine(copy.IsReadOnly);
        Console.WriteLine(copy.TextInfo.IsReadOnly);
        Console.WriteLine(copy.TextInfo.CultureName);
        Console.WriteLine(ReferenceEquals(pair.TextInfo, copy.TextInfo));
        Console.WriteLine(ReferenceEquals(pair.CompareInfo, copy.CompareInfo));
    }

    private static void Invalid(string? name, string? alt)
    {
        try { Console.WriteLine(CultureInfo.GetCultureInfo(name!, alt!).Name); }
        catch (ArgumentNullException e) { Console.WriteLine("null " + e.ParamName); }
        catch (CultureNotFoundException e) { Console.WriteLine("culture " + e.ParamName); }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Test("fr-FR", "en-US");
        Test("en-US", "de-DE");
        Test("zh-CN", "ja-JP");
        Test("en-US", "en-US");
        Test("", "en");
        Test("en", "");
        Console.WriteLine(ReferenceEquals(CultureInfo.GetCultureInfo("FR-fr", "EN-US"),
            CultureInfo.GetCultureInfo("fr-FR", "en-us")));
        Invalid(null, "en");
        Invalid("en", null);
        Invalid("en/US", "en");
        Invalid("fr", "en/US");
    }
}
