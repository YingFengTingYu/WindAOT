using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Pair(Rune r, CultureInfo culture)
    {
        Rune upper = Rune.ToUpper(r, culture);
        Rune lower = Rune.ToLower(r, culture);
        if (upper != culture.TextInfo.ToUpper(r) || lower != culture.TextInfo.ToLower(r))
            throw new InvalidOperationException("Rune / TextInfo disagreement");
        if (r.IsBmp && (upper.Value != char.ToUpper((char)r.Value, culture)
            || lower.Value != char.ToLower((char)r.Value, culture)))
            throw new InvalidOperationException("Rune / char disagreement");
        Console.WriteLine($"{r.Value} {upper.Value} {lower.Value} {Rune.ToUpperInvariant(r).Value} {Rune.ToLowerInvariant(r).Value}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Validate(Func<Rune> operation)
    {
        try { Console.WriteLine(operation().Value); }
        catch (ArgumentNullException e) { Console.WriteLine("null " + e.ParamName); }
        catch (ArgumentOutOfRangeException e) { Console.WriteLine("range " + e.ParamName); }
    }

    static void Main()
    {
        foreach (string name in new[] { "", "en-US", "tr-TR", "az-Latn-AZ" })
        {
            CultureInfo culture;
            try { culture = CultureInfo.GetCultureInfo(name); }
            catch (CultureNotFoundException) { Console.WriteLine("unsupported " + name); continue; }
            Console.WriteLine("[" + culture.Name + "]");
            foreach (int value in new[] { 0, 73, 105, 0x130, 0x131, 0x17f, 0x3a3, 0x10400, 0x10428, 0x1e922, 0x10ffff })
                Pair(new Rune(value), culture);
            Func<Rune, CultureInfo, Rune> indirect = Rune.ToUpper;
            Func<Rune, Rune> method = culture.TextInfo.ToLower;
            Console.WriteLine(indirect(new Rune('i'), culture).Value);
            Console.WriteLine(method(new Rune('I')).Value);
        }
        Validate(() => Rune.ToLower(new Rune('I'), null!));
        Validate(() => Rune.ToUpper(new Rune('i'), null!));
        Validate(() => new Rune(-1));
        Validate(() => new Rune(0x110000));
        Validate(() => new Rune('\ud801'));
        Validate(() => new Rune('\ud801', 'a'));
        Validate(() => new Rune('a', '\udc00'));
    }
}
