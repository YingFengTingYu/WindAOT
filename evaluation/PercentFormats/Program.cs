using System.Globalization;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Utf8(NumberFormatInfo format, string pattern)
    {
        Span<byte> bytes = stackalloc byte[128];
        Console.WriteLine(1234.5.TryFormat(bytes, out int length, pattern, format));
        Console.WriteLine(length);
        Console.WriteLine(Convert.ToHexString(bytes[..length]));
        Console.WriteLine((-1234).TryFormat(bytes, out length, pattern, format));
        Console.WriteLine(Convert.ToHexString(bytes[..length]));
        Console.WriteLine(1234.5.TryFormat(bytes[..1], out length, pattern, format));
        Console.WriteLine(length);
    }

    private static void Show(NumberFormatInfo format)
    {
        Console.WriteLine(format.PercentDecimalSeparator);
        Console.WriteLine(format.PercentGroupSeparator);
        Console.WriteLine(format.PercentSymbol);
        Console.WriteLine(format.PerMilleSymbol);
        Console.WriteLine((-1234).ToString("P", format));
        Console.WriteLine(1234.5.ToString("P2", format));
        Console.WriteLine((-12.5m).ToString("P1", format));
        Console.WriteLine(12.5.ToString("0.0%", format));
        Console.WriteLine(12.5m.ToString("0.0‰", format));
        Console.WriteLine(12.ToString("0'‰'", format));
        Console.WriteLine(1234.5.ToString("N1", format));
        Utf8(format, "P2");
        Utf8(format, "0.0‰");
    }

    private static void Attempt(Action change)
    {
        try { change(); Console.WriteLine("accepted"); }
        catch (ArgumentException e)
        {
            Console.WriteLine(e.GetType().Name);
            Console.WriteLine(e.ParamName);
            Console.WriteLine(e.Message);
        }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }
    }

    private static void Validate(NumberFormatInfo format)
    {
        Attempt(() => format.PercentDecimalSeparator = null!);
        Attempt(() => format.PercentDecimalSeparator = "");
        Attempt(() => format.PercentGroupSeparator = null!);
        Attempt(() => format.PercentSymbol = null!);
        Attempt(() => format.PerMilleSymbol = null!);
        Attempt(() => format.PercentDecimalSeparator = "|");
        Attempt(() => format.PercentGroupSeparator = "");
        Attempt(() => format.PercentSymbol = "");
        Attempt(() => format.PerMilleSymbol = "");
        Console.WriteLine((-1234).ToString("P1", format));
        Console.WriteLine(1.ToString("0‰", format));
    }

    private static void ChangeSymbols(NumberFormatInfo format)
    {
        // Keep the new strings alive through the format, including after GC.
        var separator = new string(':', 2);
        format.PercentDecimalSeparator = separator;
        format.PercentGroupSeparator = new string('\u202f', 1);
        format.PercentSymbol = new string("٪🙂".ToCharArray());
        format.PerMilleSymbol = new string("千分".ToCharArray());
        Console.WriteLine(ReferenceEquals(separator, format.PercentDecimalSeparator));
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var format = new NumberFormatInfo
        {
            NumberDecimalSeparator = ".",
            NumberGroupSeparator = "_",
            NumberGroupSizes = new[] { 3 },
            PercentGroupSizes = new[] { 3 },
            PercentDecimalDigits = 3,
            PercentPositivePattern = 1,
            PercentNegativePattern = 0
        };

        // Warm any cached UTF-8 symbols before changing the same instance.
        Show(format);
        ChangeSymbols(format);
        GC.Collect();
        Show(format);

        var readOnly = NumberFormatInfo.ReadOnly(format);
        var clone = (NumberFormatInfo)readOnly.Clone();
        clone.PercentDecimalSeparator = ",";
        clone.PercentGroupSeparator = "'";
        clone.PercentSymbol = "pct";
        clone.PerMilleSymbol = "permil";
        Show(clone);
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat = clone;
        var snapshot = (CultureInfo)culture.Clone();
        clone.PerMilleSymbol = "pm";
        GC.Collect();
        Console.WriteLine(12.5.ToString("0.0‰", culture));
        Console.WriteLine(12.5.ToString("0.0‰", snapshot));
        Validate(readOnly);
        Validate(format);
        Show(readOnly);
        NumberFormatInfo? absent = null;
        Attempt(() => absent!.PercentDecimalSeparator = "");
        Attempt(() => absent!.PerMilleSymbol = null!);
    }
}
