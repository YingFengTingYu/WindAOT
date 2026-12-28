using System.Globalization;
using System.Text;

static class Program
{
    static void Probe(int top, int delta)
    {
        string a = char.ConvertFromUtf32(top);
        string b = char.ConvertFromUtf32(top + delta);
        var culture = CultureInfo.InvariantCulture;
        var ti = culture.TextInfo;
        var hi = new Rune(top);
        var lo = new Rune(top + delta);
        var lower = Rune.ToLowerInvariant(hi);
        var upper = Rune.ToUpperInvariant(lo);
        if (Rune.ToLower(hi, culture) != lower || Rune.ToUpper(lo, culture) != upper ||
            ti.ToLower(hi) != lower || ti.ToUpper(lo) != upper ||
            a.ToLowerInvariant() != lower.ToString() || b.ToUpperInvariant() != upper.ToString() ||
            ti.ToLower(a) != lower.ToString() || ti.ToUpper(b) != upper.ToString())
            throw new InvalidOperationException("inconsistent case mapping");
        Span<char> scratch = stackalloc char[4];
        if (a.AsSpan().ToLowerInvariant(scratch) != 2 || new string(scratch[..2]) != lower.ToString() ||
            b.AsSpan().ToUpper(scratch, culture) != 2 || new string(scratch[..2]) != upper.ToString())
            throw new InvalidOperationException("incorrect span mapping");
        var cmp = StringComparer.OrdinalIgnoreCase;
        Console.WriteLine($"{top:X} {lower.Value:X} {upper.Value:X} {Math.Sign(cmp.Compare(a, b))} {cmp.Equals(a, b)} {cmp.GetHashCode(a) == cmp.GetHashCode(b)} {a.IndexOf(b, StringComparison.OrdinalIgnoreCase)}");
    }

    static void Main()
    {
        Probe(0x10400, 40);
        for (int i = 0x10d50; i <= 0x10d65; i++)
            Probe(i, 32);
        Probe(0x1e900, 34);
    }
}
