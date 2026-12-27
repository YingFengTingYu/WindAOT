using System.Collections;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Read(IEnumerator e)
    {
        try { return e.Current?.ToString() ?? "null"; }
        catch (Exception ex) { return ex.GetType().Name; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Values(string label, IEnumerator cursor)
    {
        Console.WriteLine(label);
        Console.WriteLine(cursor.GetType().Name);
        Console.WriteLine(cursor is IList);
        Console.WriteLine(cursor is IDisposable);
        Console.WriteLine(cursor is ICloneable);
        Console.WriteLine(Read(cursor));
        while (cursor.MoveNext()) Console.WriteLine(Read(cursor));
        Console.WriteLine(Read(cursor));
        Console.WriteLine(cursor.MoveNext());
        cursor.Reset();
        Console.WriteLine(Read(cursor));
        Console.WriteLine(cursor.MoveNext());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Iterate<T>(IEnumerable<T> values)
    {
        var iterator = values.GetEnumerator();
        Console.WriteLine(ReferenceEquals(iterator, values.GetEnumerator()));
        Console.WriteLine(iterator.GetType().GetGenericArguments()[0] == typeof(T));
        Values("generic", iterator);
        iterator.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void List(IList input, Array original)
    {
        Console.WriteLine("list");
        Console.WriteLine(ReferenceEquals(input.SyncRoot, original));
        Console.WriteLine(ReferenceEquals(input.SyncRoot, input.SyncRoot));
        Console.WriteLine(input.IsSynchronized);
        Console.WriteLine(input.IsReadOnly);
        Console.WriteLine(input.IsFixedSize);
        try { input.Clear(); Console.WriteLine(input[0]); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
        try { input[0] = (short)7; Console.WriteLine(input[0]); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
        try { input[0] = null; Console.WriteLine(input[0] ?? "null"); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
        try { input[0] = "Z"; Console.WriteLine(input[0]); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
    }

    static void Main()
    {
        int[] numbers = [31, 92];
        string[] letters = ["A", "B"];
        Iterate<int>(numbers);
        Iterate<int>(Array.Empty<int>());
        Iterate<string>(letters);
        Iterate<object>(letters);
        Iterate<object>(Array.Empty<string>());
        Values("array", numbers.GetEnumerator());
        Values("plain", ((IEnumerable)letters).GetEnumerator());
        List(numbers, numbers);
        List(letters, letters);
        try { ((ICollection<int>)numbers).Clear(); Console.WriteLine("bad"); }
        catch (Exception e) { Console.WriteLine(e.GetType().Name); }
    }
}
