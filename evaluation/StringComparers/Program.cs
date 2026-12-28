using System.Collections;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static EqualityComparer<T> DefaultFor<T>() => EqualityComparer<T>.Default;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Same<T>(IEqualityComparer<T> comparer, T left, T right) => comparer.Equals(left, right);

    static string Kind(IEqualityComparer<string>? comparer)
    {
        bool known = StringComparer.IsWellKnownOrdinalComparer((IEqualityComparer<string?>?)comparer, out bool ignoreCase);
        return $"{known}/{ignoreCase}";
    }

    static void Map(string label, IEqualityComparer<string>? comparer)
    {
        var expected = comparer ?? EqualityComparer<string>.Default;
        var map = new Dictionary<string, int>(comparer);
        var set = new HashSet<string>(comparer);
        foreach (string key in new[] { "Alpha", "alpha", "Alpha!", "", "甲🐣", new string("Alpha".ToCharArray()) })
        {
            map[key] = map.Count + 1;
            set.Add(key);
        }
        Console.WriteLine($"{label} {Kind(comparer)} {Kind(map.Comparer)} {Kind(set.Comparer)} " +
            $"{ReferenceEquals(map.Comparer, expected)} {ReferenceEquals(set.Comparer, expected)} " +
            $"{map.Count} {set.Count} {map["Alpha"]} {set.Contains("ALPHA")}");
        bool dictionary = map.TryGetAlternateLookup<ReadOnlySpan<char>>(out var alternate);
        bool hashset = set.TryGetAlternateLookup<ReadOnlySpan<char>>(out var lookup);
        Console.WriteLine($"span {dictionary} {hashset}");
        if (dictionary && hashset)
        {
            ReadOnlySpan<char> key = "_甲🐣_".AsSpan(1, 3);
            Console.WriteLine($"present {alternate[key]} {lookup.Contains(key)} " +
                $"{alternate.ContainsKey("ALPHA")} {lookup.Contains("ALPHA")} " +
                $"{alternate.ContainsKey([])} {lookup.Contains([])}");
            // Cover both hash overloads, every UTF-16 tail length, and the non-ASCII path.
            int checkedKeys = 0;
            foreach (string value in new[] { "x", "xy", "xyz", "wxyz", "é甲\0a", "Σέλας", new string('ñ', 321) })
            {
                string padded = "_" + value + "_";
                ReadOnlySpan<char> part = padded.AsSpan(1, value.Length);
                map[value] = 42;
                set.Add(value);
                if (alternate.TryGetValue(part, out int n) && n == 42 && lookup.Contains(part))
                    checkedKeys++;
            }
            Console.WriteLine($"tails {checkedKeys}");
            alternate["added"] = 73;
            Console.WriteLine($"insert {lookup.Add("added")} {map["added"]} {set.Contains("added")}");
        }
    }

    static void Main()
    {
        var comparer = DefaultFor<string>();
        var type = comparer.GetType();
        Console.WriteLine($"type {type.FullName} {type.IsSealed} {type.BaseType == typeof(EqualityComparer<string>)}");
        Console.WriteLine($"singleton {ReferenceEquals(comparer, EqualityComparer<string>.Default)} " +
            $"{ReferenceEquals(DefaultFor<object>(), EqualityComparer<object>.Default)} " +
            $"{ReferenceEquals(DefaultFor<int>(), EqualityComparer<int>.Default)} " +
            $"{ReferenceEquals(DefaultFor<Trim>(), DefaultFor<Trim>())} " +
            $"{ReferenceEquals(DefaultFor<Trim>(), DefaultFor<object>())} {ReferenceEquals(comparer, DefaultFor<object>())}");
        string sample = new string("甲🐣".ToCharArray());
        Console.WriteLine($"generic {Same(comparer, sample, "甲🐣")} {Same(comparer, "Alpha", "alpha")} " +
            $"{comparer.Equals(null, null)} {comparer.Equals(null, "")} {comparer.GetHashCode(null!)} " +
            $"{comparer.GetHashCode(sample) == sample.GetHashCode()}");
        var legacy = (IEqualityComparer)comparer;
        Console.WriteLine($"object {legacy.Equals(sample, "甲🐣")} {legacy.Equals(null, null)} " +
            $"{legacy.Equals(null, "")} {legacy.GetHashCode(null!)} {legacy.GetHashCode(sample) == sample.GetHashCode()}");
        try { legacy.Equals(1, "1"); Console.WriteLine("unexpected equality"); }
        catch (ArgumentException) { Console.WriteLine("wrong equality argument"); }
        try { legacy.GetHashCode(1); Console.WriteLine("unexpected hash"); }
        catch (ArgumentException) { Console.WriteLine("wrong hash argument"); }
        if (comparer is IAlternateEqualityComparer<ReadOnlySpan<char>, string> alternate)
        {
            ReadOnlySpan<char> span = "_甲🐣_".AsSpan(1, 3);
            Console.WriteLine($"alternate {alternate.Equals(span, sample)} {alternate.Equals([], null!)} " +
                $"{alternate.Equals([], "")} {alternate.Create(span) == sample} " +
                $"{alternate.GetHashCode(span) == comparer.GetHashCode(sample)}");
        }
        else Console.WriteLine("alternate unavailable");

        try { Same<string>(null!, "x", "x"); Console.WriteLine("unexpected null comparer"); }
        catch (NullReferenceException) { Console.WriteLine("null comparer"); }
        Map("null", null);
        Map("default", comparer);
        Map("ordinal", StringComparer.Ordinal);
        Map("ignorecase", StringComparer.OrdinalIgnoreCase);
        Map("culture", StringComparer.InvariantCultureIgnoreCase);
        var trim = new Trim();
        Map("custom", trim);
        IEqualityComparer custom = trim;
        Console.WriteLine($"custom object {custom.Equals("Alpha", "Alpha!")} {custom.Equals(null, "")} " +
            $"{custom.GetHashCode("Alpha!")} {custom.GetHashCode(null!)}");
        Console.WriteLine($"custom {Same(trim, "Alpha", "Alpha!")} {Same(trim, null!, "")} {trim.GetHashCode(null!)}");
    }

    sealed class Trim : EqualityComparer<string>
    {
        static string Key(string? value) => value?.TrimEnd('!') ?? "";
        public override bool Equals(string? x, string? y) => Key(x) == Key(y);
        public override int GetHashCode(string value) => Key(value).Length;
    }
}
