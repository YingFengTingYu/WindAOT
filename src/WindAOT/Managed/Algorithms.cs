namespace WindAOT.Managed;

// Use the same comparer dispatch for arrays and spans. Heap sort keeps the
// stack bounded even when a caller supplies data already in sorted order.
internal static class Algorithms<T>
{
    private static int Compare(T x, T y, IComparer<T>? comparer, Comparison<T>? comparison)
    {
        if (comparison != null) return comparison(x, y);
        return comparer == null ? Comparer<T>.Default.Compare(x, y) : comparer.Compare(x, y);
    }

    private static void Sift(Span<T> data, int parent, int count, IComparer<T>? comparer, Comparison<T>? comparison)
    {
        T item = data[parent];
        while (parent < count / 2)
        {
            int child = 2 * parent + 1;
            if (child + 1 < count && Compare(data[child], data[child + 1], comparer, comparison) < 0) ++child;
            if (Compare(item, data[child], comparer, comparison) >= 0) break;
            data[parent] = data[child];
            parent = child;
        }
        data[parent] = item;
    }

    public static void Sort(Span<T> data, IComparer<T>? comparer, Comparison<T>? comparison)
    {
        int n = data.Length;
        for (int i = n / 2 - 1; i >= 0; --i) Sift(data, i, n, comparer, comparison);
        while (n > 1)
        {
            --n;
            (data[0], data[n]) = (data[n], data[0]);
            Sift(data, 0, n, comparer, comparison);
        }
    }

    public static void SortArray(T[] array, int index, int length, IComparer<T>? comparer, Comparison<T>? comparison)
    {
        if (array == null) throw new ArgumentNullException();
        Sort(array.AsSpan(index, length), comparer, comparison);
    }

    public static int IndexOf(T[] array, T value, int index, int length)
    {
        if (array == null) throw new ArgumentNullException();
        if ((uint)index > array.Length || (uint)length > array.Length - index) throw new ArgumentOutOfRangeException();
        for (int i = index; i < index + length; i++)
            if (EqualityComparer<T>.Default.Equals(array[i], value)) return i;
        return -1;
    }

    public static int BinarySearch(T[] array, int index, int length, T value, IComparer<T>? comparer)
    {
        if (array == null) throw new ArgumentNullException();
        if ((uint)index > array.Length || (uint)length > array.Length - index) throw new ArgumentOutOfRangeException();
        int end = index + length;
        while (index < end)
        {
            int middle = index + ((end - index) >> 1);
            int comparison = Compare(array[middle], value, comparer, null);
            if (comparison == 0) return middle;
            if (comparison < 0) index = middle + 1;
            else end = middle;
        }
        return ~index;
    }

    public static int SpanSearch(ReadOnlySpan<T> data, T value)
    {
        int lo = 0, hi = data.Length;
        while (lo < hi)
        {
            int m = lo + (hi - lo) / 2;
            int cmp = Comparer<T>.Default.Compare(data[m], value);
            if (cmp == 0) return m;
            if (cmp < 0) lo = m + 1;
            else hi = m;
        }
        return ~lo;
    }
}
