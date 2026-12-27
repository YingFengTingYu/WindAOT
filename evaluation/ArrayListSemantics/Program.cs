using System.Collections;
using System.Runtime.CompilerServices;

sealed class CrossEquality(int code) : IEquatable<CrossEquality>
{
    public bool Equals(CrossEquality? other) => false;
    public override bool Equals(object? value) => value is string s ? s == "key" : ReferenceEquals(this, value);
    public override int GetHashCode() => code;
}
struct ValueEquality(int code) : IEquatable<ValueEquality>
{
    public bool Equals(ValueEquality other) => false;
    public override bool Equals(object? value) => value is string s ? s == "key" : value is ValueEquality other && code == other.Number;
    public int Number => code;
    public override int GetHashCode() => code;
}
enum Token : byte { A = 7, B = 8 }
class Unused { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Empty<T>(IEnumerable<T> values)
    {
        var first = values.GetEnumerator();
        var second = values.GetEnumerator();
        Console.WriteLine(typeof(T).Name);
        Console.WriteLine(first.GetType().Name);
        Console.WriteLine(ReferenceEquals(first, second));
        Console.WriteLine(first.GetType().GetGenericArguments()[0] == typeof(T));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Find(IList values, object? item)
    {
        Console.WriteLine(values.IndexOf(item));
        Console.WriteLine(values.Contains(item));
        Console.WriteLine(Array.IndexOf((Array)values, item));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Store(IList list, int index, object? value)
    {
        try { list[index] = value; Console.WriteLine(list[index] ?? "null"); }
        catch (Exception ex) { Console.WriteLine(ex.GetType().Name); }
    }

    static void Main()
    {
        Empty(Array.Empty<Unused>());
        Empty(Array.Empty<long>());
        Empty(Array.Empty<decimal>());
        Empty(Array.Empty<Unused[]>());
        var x = new CrossEquality(7);
        var v = new ValueEquality(7);
        Find(new[] { x }, x);
        Find(new[] { x }, "key");
        Find(new[] { v }, v);
        Find(new[] { v }, "key");
        Find(new object?[] { x, null }, null);
        Find(new int?[] { 1, 3 }, 3);
        Store(new int?[1], 0, 7);
        Store(new int?[1], 0, null);
        Store(new int?[1], 0, (short)7);
        Store(new long[1], 0, (short)-1);
        Store(new uint[1], 0, -1);
        Store(new Token[1], 0, (byte)7);
        Store(new int[1], 1, new object());
        Store(new string[1], 1, new object());
        Store(new string[1], 0, new object());
    }
}
