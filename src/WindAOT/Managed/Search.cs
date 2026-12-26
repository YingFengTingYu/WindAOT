namespace WindAOT.Managed;

internal static class Search<T>
{
    internal static int Find(ReadOnlySpan<T> buffer, T value, IEqualityComparer<T>? comparer, bool reverse, bool except)
    {
        comparer ??= EqualityComparer<T>.Default;
        for (int k = 0; k < buffer.Length; ++k)
        {
            int pos = reverse ? buffer.Length - 1 - k : k;
            if (comparer.Equals(buffer[pos], value) != except) return pos;
        }
        return -1;
    }

    internal static Span<T> TrimPrefix(Span<T> buffer, T value)
    {
        int k = 0;
        while (k < buffer.Length && EqualityComparer<T>.Default.Equals(buffer[k], value)) ++k;
        return buffer.Slice(k);
    }

    internal static int Any(ReadOnlySpan<T> buffer, T a, T b)
    {
        var comparer = EqualityComparer<T>.Default;
        for (int k = 0; k < buffer.Length; ++k)
            if (comparer.Equals(buffer[k], a) || comparer.Equals(buffer[k], b)) return k;
        return -1;
    }

    internal static int Range(ReadOnlySpan<T> buffer, T a, T b)
    {
        var comparer = Comparer<T>.Default;
        for (int k = 0; k < buffer.Length; ++k)
            if (comparer.Compare(a, buffer[k]) <= 0 && comparer.Compare(b, buffer[k]) >= 0) return k;
        return -1;
    }

    internal static int Sequence(ReadOnlySpan<T> buffer, ReadOnlySpan<T> value, IEqualityComparer<T>? comparer, int mode)
    {
        comparer ??= EqualityComparer<T>.Default;
        int last = buffer.Length - value.Length;
        if (mode == 5 && last != 0) return -1;
        int count = mode >= 2 ? Math.Min(last, 0) : last;
        for (int k = 0; k <= count; ++k)
        {
            int pos = mode is 1 or 3 ? last - k : k;
            int i = 0;
            while (i < value.Length && comparer.Equals(buffer[pos + i], value[i])) ++i;
            if (i == value.Length) return pos;
        }
        return -1;
    }

    internal static int Endpoint(ReadOnlySpan<T> buffer, T value, IEqualityComparer<T>? comparer, bool last)
    {
        if (buffer.IsEmpty) return -1;
        comparer ??= EqualityComparer<T>.Default;
        int index = last ? buffer.Length - 1 : 0;
        return comparer.Equals(buffer[index], value) ? index : -1;
    }

    internal static int InSet(ReadOnlySpan<T> buffer, ReadOnlySpan<T> values, IEqualityComparer<T>? comparer,
        bool reverse, bool except)
    {
        comparer ??= EqualityComparer<T>.Default;
        for (int k = 0; k < buffer.Length; ++k)
        {
            int index = reverse ? buffer.Length - 1 - k : k;
            int v = 0;
            while (v < values.Length && !comparer.Equals(buffer[index], values[v])) ++v;
            if ((v != values.Length) != except) return index;
        }
        return -1;
    }
}
