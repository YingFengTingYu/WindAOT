using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    static void Units(string s)
    {
        foreach (char c in s)
        {
            Console.Write((int)c);
            Console.Write(" ");
        }
        Console.WriteLine();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Compare(string a, string b)
    {
        var ci = StringComparison.OrdinalIgnoreCase;
        var comparer = StringComparer.OrdinalIgnoreCase;
        bool equal = string.Equals(a, b, ci);
        Console.WriteLine(Math.Sign(string.Compare(a, b, ci)));
        Console.WriteLine(Math.Sign(comparer.Compare(a, b)));
        Console.WriteLine(equal);
        Console.WriteLine(comparer.Equals(a, b));
        Console.WriteLine(!equal || a.GetHashCode(ci) == b.GetHashCode(ci));
        Console.WriteLine(!equal || comparer.GetHashCode(a) == comparer.GetHashCode(b));
    }

    static void Main()
    {
        const string text = "iI\u0130\u0131äΣ\U00010400\U00010428";
        CultureInfo culture;
        try { culture = CultureInfo.GetCultureInfo("tr-TR"); }
        catch (CultureNotFoundException) { culture = CultureInfo.InvariantCulture; }
        CultureInfo.CurrentCulture = culture;
        Console.WriteLine(culture.Name);
        Units(text.ToUpper());
        Units(text.ToLower());
        Units(text.ToUpper(culture));
        Units(text.ToLower(culture));
        Units(text.ToUpperInvariant());
        Units(text.ToLowerInvariant());
        Units(text.ToUpper(CultureInfo.InvariantCulture));
        Units(text.ToLower(CultureInfo.InvariantCulture));
        Units(culture.TextInfo.ToUpper(text));
        Units(culture.TextInfo.ToLower(text));
        Console.WriteLine((int)char.ToUpper('i'));
        Console.WriteLine((int)char.ToLower('I', culture));
        Console.WriteLine((int)char.ToUpperInvariant('\u0131'));
        Console.WriteLine((int)culture.TextInfo.ToUpper('i'));
        Console.WriteLine((int)culture.TextInfo.ToLower('I'));
        try { _ = char.ToUpper('i', null!); } catch (ArgumentNullException ex) { Console.WriteLine(ex.ParamName); }
        string upper = new string("ABC\U00010400\ud801".AsSpan());
        string lower = new string("abc\U00010428\udc00".AsSpan());
        Units(upper.ToLowerInvariant());
        Units(lower.ToUpperInvariant());
        Console.WriteLine(ReferenceEquals(upper, upper.ToUpperInvariant()));
        Console.WriteLine(ReferenceEquals(lower, lower.ToLowerInvariant()));
        Span<char> dst = stackalloc char[text.Length + 2];
        Console.WriteLine(text.AsSpan().ToUpperInvariant(dst));
        Units(new string(dst[..text.Length]));
        Console.WriteLine(text.AsSpan().ToLowerInvariant(dst));
        Units(new string(dst[..text.Length]));
        Console.WriteLine(text.AsSpan().ToUpperInvariant(dst[..3]));
        Console.WriteLine(text.AsSpan().ToUpper(dst, culture));
        Units(new string(dst[..text.Length]));
        Console.WriteLine(text.AsSpan().ToLower(dst, culture));
        Units(new string(dst[..text.Length]));
        try { _ = ((ReadOnlySpan<char>)dst[..6]).ToUpperInvariant(dst[1..]); }
        catch (InvalidOperationException) { Console.WriteLine("overlap"); }

        const string a = "\U00010400", b = "\U00010428";
        Compare(a, b);
        Compare(a + "X", b + "x");
        Compare(a, "\ud801");
        Compare("\ud801", "\ud801");
        Compare("\ud801q", b);
        Compare("\u017f", "s");
        Compare("\u0131", "I");
        string s = "x" + a + "y" + b;
        Console.WriteLine(s.IndexOf(b, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(s.LastIndexOf(a, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(s.Contains("X" + b, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(s.StartsWith("X" + b, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(s.EndsWith(a, StringComparison.OrdinalIgnoreCase));
        Console.WriteLine(s.Replace(a, "D", StringComparison.OrdinalIgnoreCase));
    }
}
