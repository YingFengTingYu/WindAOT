using System.Globalization;
using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Describe(CultureInfo c)
    {
        Console.WriteLine(c.Name);
        Console.WriteLine(c.EnglishName);
        var first = c.Parent;
        GC.Collect();
        Console.WriteLine(first.Name);
        Console.WriteLine(first.Parent.Name);
        Console.WriteLine(ReferenceEquals(first, c.Parent));
        Console.WriteLine(first.IsReadOnly);
        Console.WriteLine(c.UseUserOverride);
        Console.WriteLine(first.UseUserOverride);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Lookup(string? name, bool predefined)
    {
        try
        {
            var culture = CultureInfo.GetCultureInfo(name!, predefined);
            Console.WriteLine(culture.Name);
            Console.WriteLine(ReferenceEquals(culture, CultureInfo.GetCultureInfo(name!)));
            Console.WriteLine(culture.IsReadOnly);
        }
        catch (ArgumentNullException e) { Console.WriteLine("null " + e.ParamName); }
        catch (CultureNotFoundException e) { Console.WriteLine("unknown " + e.ParamName + "/" + e.InvalidCultureName); }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Describe(CultureInfo.InvariantCulture);
        foreach (string name in new[] { "en", "en-US", "fr-CA", "de-DE", "ja-JP", "zh-CN", "zh-TW", "zh-Hans",
                                        "zh-HK", "zh-CHS", "zh-CHT", "sr-Latn-RS", "es-419", "pt-BR" })
        {
            Console.WriteLine(name);
            Describe(new CultureInfo(name));
            Describe(CultureInfo.GetCultureInfo(name));
        }
        var copy = (CultureInfo)new CultureInfo("fr-FR", false).Clone();
        Describe(copy);
        Describe(CultureInfo.ReadOnly(copy));
        foreach (string? name in new[] { "", "en", "fr-CA", "eN-Us", "en-US-u-nu-arab", "zh-CN", "ja-JP",
                                        "es-419", "fr-ZZ", "xx-YY", "none-XY", "en/US", null })
        {
            Console.WriteLine(name ?? "null");
            Lookup(name, true);
            Lookup(name, false);
        }
    }
}
