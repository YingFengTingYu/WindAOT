using System.Collections;

internal static class SortedQueries
{
    internal static void Run()
    {
        ReadOnlyViews();
        CaseInsensitiveKeys();
        RemoveAndRebalance();
        DelegateComparer();
    }

    private static void ReadOnlyViews()
    {
        var pages = new SortedDictionary<string, long>(StringComparer.Ordinal)
        {
            { "page2", 22 }, { "Page2", 12 }, { "page10", 10 }, { "page1", 1L << 40 }
        };
        var keys = pages.Keys;
        var snapshot = keys.ToArray();
        Console.WriteLine(string.Join("|", snapshot));
        var stages = new Dictionary<string, IReadOnlyDictionary<string, long>>(StringComparer.Ordinal)
        {
            { "before", pages },
            { "after", new SortedDictionary<string, long>(StringComparer.Ordinal)
                { ["page2"] = 22, ["page1"] = 9, ["page10"] = 10 } }
        };
        GC.Collect();
        var before = stages["before"];
        var after = stages["after"];
        Console.WriteLine(before.Count(pair => !after.TryGetValue(pair.Key, out long n) || n != pair.Value));
        Console.WriteLine(after.Any(pair => !before.TryGetValue(pair.Key, out long n) || n != pair.Value));
        Console.WriteLine(before.Keys.Except(after.Keys).Any());
        Console.WriteLine(before["page1"]);
        foreach (var pair in before)
            Console.WriteLine($"{pair.Key}={pair.Value}");
        var names = ((IDictionary)pages).Keys.Cast<string>().ToHashSet(StringComparer.Ordinal);
        Console.WriteLine(names.Count);
        Console.WriteLine(pages.Remove("Page2"));
        Console.WriteLine($"{keys.Count} {before.Count} {snapshot.Length}");
        Console.WriteLine($"{pages.TryGetValue("Page2", out long missing)} {missing}");
        try { Console.WriteLine(pages["missing"]); }
        catch (KeyNotFoundException) { Console.WriteLine("missing key"); }
        try { pages.Add(null!, 0); }
        catch (ArgumentNullException) { Console.WriteLine("null key"); }
    }

    private static void CaseInsensitiveKeys()
    {
        var map = new SortedDictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        IDictionary<string, long> dictionary = map;
        dictionary.Add("beta", 5);
        dictionary.Add("Alpha", 6);
        try { dictionary.Add("ALPHA", 8); }
        catch (ArgumentException) { Console.WriteLine("duplicate key"); }
        Console.WriteLine($"{dictionary.Count} {dictionary["aLpHa"]} {map.ContainsKey("BETA")}");
        Console.WriteLine(map.Comparer == StringComparer.OrdinalIgnoreCase);
        var iterator = map.GetEnumerator();
        Console.WriteLine(iterator.MoveNext());
        dictionary["BeTa"] = 11;
        try { Console.WriteLine(iterator.MoveNext()); }
        catch (InvalidOperationException) { Console.WriteLine("value changed"); }
        Console.WriteLine(string.Join("|", dictionary.Keys.ToArray()));
        foreach (long value in map.Values.ToArray()) Console.WriteLine(value);
        var keyIterator = map.Keys.GetEnumerator();
        Console.WriteLine(keyIterator.MoveNext());
        ICollection<KeyValuePair<string, long>> entries = map;
        Console.WriteLine(entries.Remove(new("BETA", 12)));
        Console.WriteLine(entries.Remove(new("BETA", 11)));
        try { Console.WriteLine(keyIterator.MoveNext()); }
        catch (InvalidOperationException) { Console.WriteLine("key removed"); }
        Console.WriteLine(map.ContainsValue(6));
        map.Clear();
        Console.WriteLine(map.Count);
    }

    private sealed class Descending : Comparer<int>
    {
        public override int Compare(int x, int y) => y.CompareTo(x);
    }

    private static void RemoveAndRebalance()
    {
        var numbers = new SortedDictionary<int, string>();
        for (int i = 0; i < 37; ++i)
            numbers.Add(i * 17 % 37 - 18, i.ToString());
        var copy = new SortedDictionary<int, string>(numbers, new Descending());
        for (int i = -18; i <= 18; i += 3) copy.Remove(i);
        GC.Collect();
        Console.WriteLine($"{numbers.Keys.First()} {copy.Keys.First()} {copy.Count}");
        long digest = 0;
        foreach (KeyValuePair<int, string> entry in copy)
        {
            if (entry.Value != numbers[entry.Key]) throw new InvalidOperationException();
            digest = unchecked(digest * 31 + entry.Key);
        }
        Console.WriteLine(digest);
    }

    private static void DelegateComparer()
    {
        Comparer<int> descending = new Descending();
        Console.WriteLine(descending.Compare(-1, 3) > 0);
        Console.WriteLine(Comparer<int>.Default.Compare(-1, 3) < 0);
        int direction = -1;
        var byLength = Comparer<string>.Create((left, right) => direction * left.Length.CompareTo(right.Length));
        var words = new SortedDictionary<string, long>(byLength)
        {
            { "a", 1 }, { "four", 4 }, { "two", 3 }
        };
        GC.Collect();
        Console.WriteLine(byLength.Compare("a", "two") > 0);
        Console.WriteLine(words.Comparer.Compare("a", "two") > 0);
        Console.WriteLine(string.Join("|", words.Keys.ToArray()));
        Console.WriteLine(words["abc"]);
        try { words.Add("same", 0); }
        catch (ArgumentException) { Console.WriteLine("duplicate length"); }
        try { Comparer<int>.Create(null!); }
        catch (ArgumentNullException) { Console.WriteLine("null comparison"); }
    }
}
