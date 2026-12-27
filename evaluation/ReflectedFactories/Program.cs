using System.Collections;
using System.Runtime.CompilerServices;

static class Program
{
    static void Main()
    {
        var known = Array.CreateInstance(typeof(Known), 1);
        known.SetValue(new Known(), 0);
        var empty = Array.CreateInstance(typeof(Empty), 0);
        var fromType = Array.CreateInstanceFromArrayType(typeof(FromType[]), 1);

        var a = typeof(IEnumerable<Known>).GetMethod("GetEnumerator")!;
        var b = typeof(IEnumerable<Empty>).GetMethod("GetEnumerator")!;
        var c = typeof(IEnumerable<FromType>).GetMethod("GetEnumerator")!;
        Test(a.Invoke(known, null)!, (Func<IEnumerator<Known>>)a.CreateDelegate(typeof(Func<IEnumerator<Known>>), known), true);
        Test(b.Invoke(empty, null)!, (Func<IEnumerator<Empty>>)b.CreateDelegate(typeof(Func<IEnumerator<Empty>>), empty), false);
        Test(c.Invoke(fromType, null)!, (Func<IEnumerator<FromType>>)c.CreateDelegate(typeof(Func<IEnumerator<FromType>>), fromType), true);

        var multi = Array.CreateInstance(typeof(Multi), 1, 1);
        Console.WriteLine(multi.Rank == 2);
        var d = typeof(IEnumerable<Multi>).GetMethod("GetEnumerator")!;
        var plain = new Plain<Multi>();
        Console.WriteLine(ReferenceEquals(plain, d.Invoke(plain, null)));
        var unknown = Create(typeof(Unknown));
        Console.WriteLine(unknown.GetType().GetElementType() == typeof(Unknown));
        var e = typeof(IEnumerable<Unknown>).GetMethod("GetEnumerator")!;
        var other = new Plain<Unknown>();
        Console.WriteLine(ReferenceEquals(other, e.Invoke(other, null)));
        var counted = Array.CreateInstance(typeof(Counted), new int[] { 2, 3 });
        Console.WriteLine(counted.Length == 6);
        var f = typeof(IEnumerable<Counted>).GetMethod("GetEnumerator")!;
        var third = new Plain<Counted>();
        Console.WriteLine(ReferenceEquals(third, f.Invoke(third, null)));
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Array Create(Type element) => Array.CreateInstance(element, 1);
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Test<T>(object value, Func<IEnumerator<T>> make, bool populated)
    {
        var cursor = make();
        var again = make();
        GC.Collect();
        Console.WriteLine(value is IEnumerator<T>);
        Console.WriteLine(value.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(cursor.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(ReferenceEquals(cursor, again) == !populated);
        Console.WriteLine(cursor.MoveNext() == populated);
    }
}
sealed class Known;
sealed class Empty;
sealed class FromType;
sealed class Multi;
sealed class Unknown;
sealed class Counted;
sealed class Plain<T> : IEnumerable<T>, IEnumerator<T>
{
    public IEnumerator<T> GetEnumerator() => this;
    IEnumerator IEnumerable.GetEnumerator() => this;
    public bool MoveNext() => false;
    public void Reset() { }
    public void Dispose() { }
    public T Current => default!;
    object? IEnumerator.Current => Current;
}
