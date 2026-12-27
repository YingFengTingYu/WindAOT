using System.Buffers;

// Exercise ordinary application IL including a forwarded instance call.
readonly struct Words
{
    private readonly SearchValues<string> _data;
    public Words(string[] items, StringComparison mode) => _data = SearchValues.Create(items, mode);
    public bool Contains(string value) => _data.Contains(value);
    public int Index(ReadOnlySpan<char> text) => text.IndexOfAny(_data);
}

static class Program
{
    static void Probe(Words words, string value)
    {
        Console.WriteLine(words.Contains(value));
        Console.WriteLine(words.Index(value.AsSpan()));
    }

    static void Reject(string[] items, StringComparison mode)
    {
        try
        {
            _ = new Words(items, mode);
            Console.WriteLine("accepted");
        }
        catch (ArgumentNullException e) { Console.WriteLine("ArgumentNullException"); Console.WriteLine(e.ParamName); }
        catch (ArgumentException e) { Console.WriteLine(e.GetType().Name); Console.WriteLine(e.ParamName); }
    }

    static void Main()
    {
        foreach (var mode in new[] { StringComparison.Ordinal, StringComparison.OrdinalIgnoreCase })
        {
            Console.WriteLine((int)mode);
            string[] items = ["abc", "abcdef", "bc", "bc", "Äpfel", "Σ", "ß", "a\0b", "\U00010428"];
            var words = new Words(items, mode);
            items[0] = "mutated";
            GC.Collect();
            foreach (string value in new[] { "abc", "ABC", "abcdef", "ab", "abcde", "xabcdef", "xbCabc",
                "mutated", "ÄPFEL", "ς", "ss", "A\0B", "a\0", "\U00010400", "x\U00010400!", "\ud801", "", null })
                Probe(words, value);

            var broken = new Words(["\ud801", "\udc28"], mode);
            Probe(broken, "\ud801");
            Probe(broken, "\U00010428");
            var single = new Words(["hello"], mode);
            Probe(single, "Hello");
            Probe(single, "hello!");
            Probe(single, null);
            var empty = new Words([], mode);
            Probe(empty, "");
            Probe(empty, "a");
            Probe(empty, null);
            var withEmpty = new Words(["", "yes"], mode);
            Probe(withEmpty, "");
            Probe(withEmpty, "YES");
            Probe(withEmpty, "no");
            Probe(withEmpty, null);
        }

        Reject(["ok", null], StringComparison.Ordinal);
        Reject([null], StringComparison.OrdinalIgnoreCase);
        foreach (int invalid in new[] { -1, 0, 1, 2, 3, 6, int.MaxValue })
            Reject([null], (StringComparison)invalid);
        Reject([], StringComparison.CurrentCulture);
        Reject(["ok"], StringComparison.InvariantCultureIgnoreCase);
        try { Console.WriteLine(default(Words).Contains(null)); }
        catch (NullReferenceException) { Console.WriteLine("null receiver"); }

        var bytes = SearchValues.Create(new byte[] { 1, 255 });
        Console.WriteLine(bytes.Contains(255));
        Console.WriteLine(bytes.Contains(0));
        var chars = SearchValues.Create("AΣ");
        Console.WriteLine(chars.Contains('Σ'));
        Console.WriteLine(chars.Contains('a'));
    }
}
