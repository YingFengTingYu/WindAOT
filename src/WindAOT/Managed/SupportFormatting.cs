namespace WindAOT.Managed;

internal static class SupportFormatting
{
    public static string WideUnsigned(UInt128 value)
    {
        var digits = new char[39];
        int start = digits.Length;
        do
        {
            digits[--start] = (char)('0' + (int)(value % 10));
            value /= 10;
        } while (value != 0);
        return new string(digits, start, digits.Length - start);
    }
}

internal static class ImmutableMaps
{
    public static ImmutableMap<K,V> ToFrozenDictionary<K,V>(IEnumerable<KeyValuePair<K,V>> entries, IEqualityComparer<K>? comparer) where K : notnull
        => new(entries, comparer);
}

internal sealed class ImmutableMap<K,V> : System.Collections.ObjectModel.ReadOnlyDictionary<K,V> where K : notnull
{
    public ImmutableMap(IEnumerable<KeyValuePair<K,V>> entries, IEqualityComparer<K>? comparer)
        : base(new Dictionary<K,V>(entries, comparer)) { }
}
