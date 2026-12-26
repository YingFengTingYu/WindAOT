using System.Collections;

namespace WindAOT.Managed;

// Arrays implement these CLI interfaces without ordinary method bodies in metadata.
internal static class ArrayView<T>
{
    public static int get_Count(T[] array) => array.Length;
    public static bool get_IsReadOnly(T[] array) => true;
    public static T get_Item(T[] array, int index)
    {
        if ((uint)index >= array.Length) throw new ArgumentOutOfRangeException(nameof(index));
        return array[index];
    }

    public static void set_Item(T[] array, int index, T item)
    {
        if ((uint)index >= array.Length) throw new ArgumentOutOfRangeException(nameof(index));
        array[index] = item;
    }

    public static bool Contains(T[] array, T value) => IndexOf(array, value) >= 0;
    public static int IndexOf(T[] array, T value)
    {
        for (int i = 0; i < array.Length; i++) if (EqualityComparer<T>.Default.Equals(array[i], value)) return i;
        return -1;
    }

    public static void CopyTo(T[] array, T[] dest, int index) => Array.Copy(array, 0, dest, index, array.Length);
    public static IEnumerator<T> GetEnumerator(T[] array) => new Cursor(array);
    public static void Clear(T[] array) => throw new NotSupportedException();
    public static void Insert(T[] array, int index, T value) => throw new NotSupportedException();
    public static void RemoveAt(T[] array, int index) => throw new NotSupportedException();
    public static bool Remove(T[] array, T value) => throw new NotSupportedException();
    public static void Add(T[] array, T value) => throw new NotSupportedException();

    private sealed class Cursor(T[] source) : IEnumerator<T>
    {
        private int index = -1;
        public bool MoveNext() => index < source.Length && ++index < source.Length;
        public void Reset() => index = -1;
        public T Current => (uint)index < source.Length ? source[index] : throw new InvalidOperationException();
        object? IEnumerator.Current => Current;
        public void Dispose() { }
    }
}
