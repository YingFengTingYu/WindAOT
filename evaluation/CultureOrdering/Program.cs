using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    static void Sign(string label, int value) =>
        Console.WriteLine(label + (value < 0 ? " -" : value > 0 ? " +" : " ="));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Untyped(IComparable x, IComparable y) => x.CompareTo(y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Typed(IComparable<string> x, string y) => x.CompareTo(y);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Pair(string x, string y)
    {
        Sign("CompareTo string", x.CompareTo(y));
        Sign("CompareTo object", x.CompareTo((object)y));
        Sign("IComparable", Untyped(x, y));
        Sign("IComparable<string>", Typed(x, y));
        Sign("Compare", string.Compare(x, y));
        Sign("Comparer<string>", Comparer<string>.Default.Compare(x, y));
        Sign("Comparer", System.Collections.Comparer.Default.Compare(x, y));
        Sign("Ordinal", StringComparer.Ordinal.Compare(x, y));
        Sign("OrdinalIgnoreCase", StringComparer.OrdinalIgnoreCase.Compare(x, y));
        for (int mode = 0; mode < 6; ++mode)
            Sign("mode " + mode, string.Compare(x, y, (StringComparison)mode));
        Console.WriteLine("CompareOrdinal " + string.CompareOrdinal(x, y));
    }

    static void Order(string label, IEnumerable<string?> values)
    {
        Console.Write(label);
        foreach (string? value in values)
            Console.Write(" " + (value ?? "<null>"));
        Console.WriteLine();
    }

    static void Sort()
    {
        string?[] source = ["z", "B", null, "a"];
        var array = (string?[])source.Clone();
        Array.Sort(array);
        Order("Array", array);
        var list = new List<string?>(source);
        list.Sort();
        Order("List", list);
        Order("OrderBy", source.OrderBy(x => x));
        Order("OrderBy ordinal", source.OrderBy(x => x, StringComparer.Ordinal));
        Array.Sort(array, StringComparer.OrdinalIgnoreCase);
        Order("Array ordinal ignore case", array);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Switch(string culture)
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        Sign(culture + " umlaut", "ä".CompareTo("z"));
        Sign(culture + " generic", Comparer<string>.Default.Compare("ä", "z"));
        Sign(culture + " invariant", string.Compare("ä", "z", StringComparison.InvariantCulture));
        Sign(culture + " I", string.Compare("I", "ı", StringComparison.CurrentCultureIgnoreCase));
    }

    enum Level : short { Low = -17, High = 61 }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CapturedComparers()
    {
        var swedish = CultureInfo.GetCultureInfo("sv-SE");
        CultureInfo.CurrentCulture = swedish;
        var first = StringComparer.CurrentCulture;
        var second = new System.Collections.Comparer(swedish);
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("de-DE");
        Sign("captured comparer", first.Compare("ä", "z"));
        Sign("captured objects", second.Compare("ä", "z"));
        Sign("live comparer", StringComparer.CurrentCulture.Compare("ä", "z"));
        Sign("explicit culture", string.Compare("ä", "z", false, swedish));
        Sign("indexed culture", string.Compare("xa\u0308", 1, "z", 0, 3, swedish, CompareOptions.None));
        Sign("span", "a\u0308".AsSpan().CompareTo("ä".AsSpan(), StringComparison.CurrentCulture));
        Sign("invariant", System.Collections.Comparer.DefaultInvariant.Compare("ä", "z"));
        Sign("boxed signed", second.Compare(-1, 3));
        Sign("boxed unsigned", second.Compare(ulong.MaxValue, 3UL));
        Sign("boxed enum", second.Compare(Level.Low, Level.High));
        Sign("boxed double", second.Compare(double.NaN, 0.0));
        object[] values = [7, -1, 2];
        Array.Sort(values, second);
        Console.WriteLine((int)values[0] == -1 && (int)values[1] == 2 && (int)values[2] == 7);
        try { second.Compare(1, 1L); }
        catch (ArgumentException) { Console.WriteLine("mismatch"); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Equality(string a, string b, StringComparison mode)
    {
        var comparer = StringComparer.FromComparison(mode);
        var words = new Dictionary<string, int>(comparer) { [a] = 17 };
        Console.WriteLine(string.Equals(a, b, mode) && a.Equals(b, mode)
            && comparer.Equals(a, b) && comparer.Compare(a, b) == 0);
        Console.WriteLine(a.GetHashCode(mode) == b.GetHashCode(mode)
            && a.GetHashCode(mode) == string.GetHashCode(b.AsSpan(), mode)
            && comparer.GetHashCode(a) == comparer.GetHashCode(b));
        Console.WriteLine(words.TryGetValue(b, out int n) && n == 17);
    }

    static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
        Console.WriteLine("titles");
        Pair("prefix baseline", "prefix Windows");
        Console.WriteLine("canonical equivalence");
        Pair("a\u0308", "ä");
        Console.WriteLine("embedded null");
        Pair("x\0y", "xy");
        Sign("both null", string.Compare(null, null));
        Sign("null first", string.Compare(null, ""));
        Sign("null last", "x".CompareTo((string?)null));
        Sort();
        Switch("sv-SE");
        Switch("de-DE");
        Switch("tr-TR");
        Equality("I", "ı", StringComparison.CurrentCultureIgnoreCase);
        Switch("en-US");
        Equality("a\u0308", "ä", StringComparison.CurrentCulture);
        Equality("x\0y", "xy", StringComparison.InvariantCulture);
        Equality("A\u0308", "ä", StringComparison.InvariantCultureIgnoreCase);
        CapturedComparers();
    }
}
