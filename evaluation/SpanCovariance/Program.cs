using System.Runtime.CompilerServices;

internal static class Program
{
    private class Entry { }
    private sealed class Child : Entry { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsExact<T>(T[] source) => source.GetType() == typeof(T[]);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool IsDifferent<T>(T[] source) => typeof(T[]) != source.GetType();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Verify<T>(T[] source, T value, bool exact) where T : class
    {
        if (IsExact(source) != exact || IsDifferent(source) == exact)
            throw new Exception("Array identity used its declared type");
        ReadOnlySpan<T> read = source;
        if (read.Length != source.Length) throw new Exception("Missing read-only span");
        try
        {
            var write = new Span<T>(source);
            if (!exact || write.Length != source.Length) throw new Exception("Invalid writable span");
            if (write.Length > 0)
            {
                write[0] = value;
                if (!ReferenceEquals(source[0], value)) throw new Exception("Span write missed the array");
            }
        }
        catch (ArrayTypeMismatchException) when (!exact) { }
        try
        {
            var slice = new Span<T>(source, 0, source.Length);
            if (!exact || slice.Length != source.Length) throw new Exception("Invalid writable slice");
        }
        catch (ArrayTypeMismatchException) when (!exact) { }
        if (new Span<T>(null).Length != 0) throw new Exception("Null array must become an empty span");
        try { _ = IsExact<T>(null!); throw new Exception("Lost GetType null check"); }
        catch (NullReferenceException) { }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Check(object[] values)
    {
        ReadOnlySpan<object> readable = values;
        Console.WriteLine(readable.Length);
        try { Span<object> write = values; Console.WriteLine(write.Length); }
        catch (ArrayTypeMismatchException e) { Console.WriteLine(e.HResult); }
        try { Console.WriteLine(values.AsSpan(0, values.Length).Length); }
        catch (ArrayTypeMismatchException) { Console.WriteLine("slice"); }
        if (values.Length == 0) return;
        try
        {
            ref var slot = ref values[0];
            slot = new object();
            Console.WriteLine("write");
        }
        catch (ArrayTypeMismatchException) { Console.WriteLine("address"); }
    }

    private static void Main()
    {
        Check(new string[1]);
        Check(Array.Empty<string>());
        Check(new object[1]);
        Check(Array.Empty<object>());
        Verify<object>(new string[1], new object(), false);
        Verify<object>(new object[1], new object(), true);
        Verify<string>(new string[1], "item", true);
        Verify<Entry>(new Child[1], new Entry(), false);
        Verify<Entry>(Array.Empty<Child>(), new Entry(), false);
        Verify<Entry>(new Entry[1], new Child(), true);
        Verify<Entry[]>(new Child[1][], new Entry[1], false);
        Verify<Entry[]>(new Entry[1][], new Entry[1], true);
    }
}
