using System.Globalization;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Main()
    {
        // Compare both unmodified host defaults before setting any override.
        var numeric = CultureInfo.CurrentCulture;
        var initial = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine(initial.Name);
        Console.WriteLine(initial.IsReadOnly);
        Console.WriteLine(ReferenceEquals(initial, CultureInfo.CurrentUICulture));

        var fallback = new CultureInfo("fr-FR");
        CultureInfo.DefaultThreadCurrentUICulture = fallback;
        Console.WriteLine(ReferenceEquals(fallback, CultureInfo.CurrentUICulture));
        CultureInfo.DefaultThreadCurrentUICulture = null;
        GC.Collect();
        Console.WriteLine(ReferenceEquals(initial, CultureInfo.CurrentUICulture));

        CultureInfo.CurrentUICulture = new CultureInfo("ja-JP");
        CultureInfo.DefaultThreadCurrentUICulture = fallback;
        Console.WriteLine(CultureInfo.CurrentUICulture.Name);
        Console.WriteLine(CultureInfo.CurrentCulture.Name == "");
        Console.WriteLine(initial.Name);
        Console.WriteLine("UI culture end");
        // Windows can select the same name through two separate lookups.
        Console.WriteLine(ReferenceEquals(numeric, initial));
    }
}
