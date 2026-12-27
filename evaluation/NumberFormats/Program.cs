using System.Globalization;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    private static void Digits(NumberFormatInfo format)
    {
        format.NumberDecimalDigits = 4;
        format.CurrencyDecimalDigits = 1;
        format.PercentDecimalDigits = 3;
        Console.WriteLine(format.NumberDecimalDigits);
        Console.WriteLine(format.CurrencyDecimalDigits);
        Console.WriteLine(format.PercentDecimalDigits);
        Console.WriteLine((-1234).ToString("N", format));
        Console.WriteLine((-1234.5m).ToString("C", format));
        Console.WriteLine((-12.5).ToString("P", format));
        Console.WriteLine((-12.5).ToString("P1", format));
        format.PercentDecimalDigits = 99;
        Console.WriteLine(1m.ToString("P", format).Length);
        format.PercentDecimalDigits = 0;
        Console.WriteLine(1.ToString("P", format));
    }

    private static void Patterns(NumberFormatInfo format)
    {
        for (int i = 0; i <= 4; ++i)
        {
            format.NumberNegativePattern = i;
            Console.WriteLine((-1234).ToString("N0", format));
            Console.WriteLine((-1234.5m).ToString("N1", format));
        }
        for (int i = 0; i <= 3; ++i)
        {
            format.PercentPositivePattern = i;
            format.CurrencyPositivePattern = i;
            Console.WriteLine(12.5.ToString("P1", format));
            Console.WriteLine(1234.ToString("C0", format));
        }
        for (int i = 0; i <= 11; ++i)
        {
            format.PercentNegativePattern = i;
            Console.WriteLine((-12.5m).ToString("P1", format));
        }
        for (int i = 0; i <= 16; ++i)
        {
            format.CurrencyNegativePattern = i;
            Console.WriteLine((-1234).ToString("C0", format));
        }
        Console.WriteLine((-1234.5m).ToString("C1", format));
        Console.WriteLine((-1234.5).ToString("C1", format));
    }

    private static void Copies(NumberFormatInfo format)
    {
        var readOnly = NumberFormatInfo.ReadOnly(format);
        var clone = (NumberFormatInfo)readOnly.Clone();
        clone.NumberNegativePattern = 0;
        clone.PercentDecimalDigits = 2;
        Console.WriteLine(readOnly.IsReadOnly);
        Console.WriteLine(clone.IsReadOnly);
        Console.WriteLine(readOnly.NumberNegativePattern);
        Console.WriteLine(readOnly.PercentDecimalDigits);
        Console.WriteLine((-12).ToString("N", clone));
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat = clone;
        var copy = (CultureInfo)culture.Clone();
        clone.NumberNegativePattern = 3;
        GC.Collect();
        Console.WriteLine((-12).ToString("N", culture));
        Console.WriteLine((-12).ToString("N", copy));
        Console.WriteLine(12.5.ToString("P", copy));
    }

    private static void Attempt(Action write)
    {
        try
        {
            write();
            Console.WriteLine("accepted");
        }
        catch (ArgumentOutOfRangeException e)
        {
            Console.WriteLine(e.ParamName);
            Console.WriteLine((int)e.ActualValue!);
            Console.WriteLine(e.Message);
        }
        catch (InvalidOperationException e) { Console.WriteLine(e.Message); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }
    }

    private static void Validation(NumberFormatInfo format)
    {
        var frozen = NumberFormatInfo.ReadOnly(format);
        Attempt(() => format.NumberNegativePattern = -1);
        Attempt(() => format.CurrencyNegativePattern = 17);
        Attempt(() => format.PercentDecimalDigits = 100);
        Attempt(() => frozen.PercentDecimalDigits = -1);
        Attempt(() => frozen.NumberNegativePattern = 5);
        Attempt(() => frozen.PercentNegativePattern = 12);
        Attempt(() => frozen.NumberNegativePattern = 2);
        Attempt(() => frozen.PercentDecimalDigits = 4);
        NumberFormatInfo? absent = null;
        Attempt(() => absent!.PercentDecimalDigits = 101);
        Console.WriteLine(format.NumberNegativePattern);
        Console.WriteLine(format.CurrencyNegativePattern);
        Console.WriteLine(format.PercentDecimalDigits);
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var format = new NumberFormatInfo { NegativeSign = "~", CurrencySymbol = "USD", PercentSymbol = "pct" };
        Digits(format);
        Patterns(format);
        Copies(format);
        Validation(format);
        Console.WriteLine("number formats end");
    }
}
