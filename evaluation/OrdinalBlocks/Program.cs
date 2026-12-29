using System.Runtime.CompilerServices;

static class Program
{
    // A block with several differences must order by the lowest UTF-16
    // index even when the highest address corresponds to the low bits.
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Compare(ReadOnlySpan<char> left, ReadOnlySpan<char> right) =>
        left.CompareTo(right, StringComparison.Ordinal);

    static void Check(string a, int startA, string b, int startB, int length)
    {
        var left = a.AsSpan(startA, length);
        var right = b.AsSpan(startB, length);
        int expected = 0;
        for (int i = 0; i < length; ++i)
        {
            expected = left[i] - right[i];
            if (expected != 0) break;
        }

        int span = Compare(left, right);
        int slice = string.CompareOrdinal(a, startA, b, startB, length);
        if (Math.Sign(span) != Math.Sign(expected) || Math.Sign(slice) != Math.Sign(expected))
            throw new InvalidOperationException("UTF-16 comparison did not use the first difference.");
        Console.WriteLine(slice);
    }

    static void Prefix(string left, string right)
    {
        Console.WriteLine(string.CompareOrdinal(left, right));
        Console.WriteLine(string.Compare(left, right, StringComparison.Ordinal));
        Console.WriteLine(string.CompareOrdinal(left, 0, right, 0, 12));
        Console.WriteLine(Compare(left, right));
    }

    static void Main()
    {
        Check("aZZZ", 0, "bAAA", 0, 4);
        Check("_aZZZ/", 1, "..bAAA!", 2, 4);
        Check("abcdZaaa", 0, "abcdAzzz", 0, 8);
        Check("zz_aZ_", 2, "._bA_", 1, 4);
        Check("_01aZZ", 1, "..01bAA", 2, 5);
        Check("\u2000\u0130\0z", 0, "\u2000\u0131\0a", 0, 4);
        Check("xabcde1", 1, "xxabcde2", 2, 5);
        Check("\ud801\udc00zz", 0, "\ud801\udc28aa", 0, 4);
        Console.WriteLine(Compare("same", "same!"));
        Prefix("", "Z");
        Prefix("\0A", "");
        Prefix("a", "ab");
        Prefix("ab", "a");
        Prefix("a", "a\0X");
        Prefix("ab", "abXY");
        // Some CoreLib versions load the first UTF-16 code unit directly.
        // Exercise the empty terminator, unsigned width and equal first units.
        Console.WriteLine(string.Compare("", "\uffff", StringComparison.Ordinal));
        Console.WriteLine(string.Compare(new string('\uffff', 2), "\0", StringComparison.Ordinal));
        Console.WriteLine(string.Compare("\ud800a", "\ud800z", StringComparison.Ordinal));
        Console.WriteLine(string.Compare(null, "", StringComparison.Ordinal));
    }
}
