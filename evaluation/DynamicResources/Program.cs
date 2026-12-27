using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.VisualBasic;

internal static class Program
{
    [UnsafeAccessor(UnsafeAccessorKind.StaticMethod, Name = "GetResourceString")]
    private static extern string? Lookup([UnsafeAccessorType("System.SR, Microsoft.VisualBasic.Core")] object? marker,
        string key, string? fallback);

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Console.WriteLine(typeof(ErrObject).Name);
        foreach (string key in new[] { "Argument_InvalidValue", "General_ArgumentNullException",
                                      "Argument_InvalidValue1", "NoSuchResource_51", "", "Argument_InvalidValue" })
        {
            Console.WriteLine(Lookup(null, key, "fallback") ?? "<null>");
            Console.WriteLine(Lookup(null, key, null) ?? "<null>");
        }
        try { Console.WriteLine(Lookup(null, null!, "invalid")); }
        catch (ArgumentNullException e) { Console.WriteLine(e.ParamName); }
    }
}
