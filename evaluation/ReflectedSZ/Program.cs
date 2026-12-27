using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    static void Main()
    {
        Cat[] cats = [new Cat()];
        var empty = new Cat[0];
        Cat[][] nested = [cats];
        string[] strings = ["alpha"];
        var packets = Make(new Packet());

        var cat = typeof(IEnumerable<Cat>).GetMethod("GetEnumerator")!;
        var animal = typeof(IEnumerable<Animal>).GetMethod("GetEnumerator")!;
        var obj = typeof(IEnumerable<object>).GetMethod("GetEnumerator")!;
        var jagged = typeof(IEnumerable<Cat[]>).GetMethod("GetEnumerator")!;
        var jaggedBase = typeof(IEnumerable<Animal[]>).GetMethod("GetEnumerator")!;
        var text = typeof(IEnumerable<string>).GetMethod("GetEnumerator")!;
        var pack = typeof(IEnumerable<Packet>).GetMethod("GetEnumerator")!;

        Check((IEnumerator<Cat>)cat.Invoke(cats, null)!,
            (Func<IEnumerator<Cat>>)cat.CreateDelegate(typeof(Func<IEnumerator<Cat>>), cats), true);
        Check((IEnumerator<Cat>)cat.Invoke(empty, null)!,
            (Func<IEnumerator<Cat>>)cat.CreateDelegate(typeof(Func<IEnumerator<Cat>>), empty), false);
        Check((IEnumerator<Animal>)animal.Invoke(cats, null)!,
            (Func<IEnumerator<Animal>>)animal.CreateDelegate(typeof(Func<IEnumerator<Animal>>), cats), true);
        Check((IEnumerator<Animal>)animal.Invoke(empty, null)!,
            (Func<IEnumerator<Animal>>)animal.CreateDelegate(typeof(Func<IEnumerator<Animal>>), empty), false);
        Check((IEnumerator<object>)obj.Invoke(strings, null)!,
            (Func<IEnumerator<object>>)obj.CreateDelegate(typeof(Func<IEnumerator<object>>), strings), true);
        Check((IEnumerator<string>)text.Invoke(strings, null)!,
            (Func<IEnumerator<string>>)text.CreateDelegate(typeof(Func<IEnumerator<string>>), strings), true);
        Check((IEnumerator<Cat[]>)jagged.Invoke(nested, null)!,
            (Func<IEnumerator<Cat[]>>)jagged.CreateDelegate(typeof(Func<IEnumerator<Cat[]>>), nested), true);
        Check((IEnumerator<Animal[]>)jaggedBase.Invoke(nested, null)!,
            (Func<IEnumerator<Animal[]>>)jaggedBase.CreateDelegate(typeof(Func<IEnumerator<Animal[]>>), nested), true);
        Check((IEnumerator<Packet>)pack.Invoke(packets, null)!,
            (Func<IEnumerator<Packet>>)pack.CreateDelegate(typeof(Func<IEnumerator<Packet>>), packets), true);

        var own = new Plain<Cat>();
        Console.WriteLine(ReferenceEquals(own, cat.Invoke(own, null)));
        Console.WriteLine(typeof(MetadataOnly[]).GetElementType() == typeof(MetadataOnly));
        var marker = new Plain<MetadataOnly>();
        var metadata = typeof(IEnumerable<MetadataOnly>).GetMethod("GetEnumerator")!;
        Console.WriteLine(ReferenceEquals(marker, metadata.Invoke(marker, null)));

        // Value elements use their existing typed dispatch. Reflection still
        // validates the receiver and argument count before entering a thunk.
        var integers = typeof(IEnumerable<int>).GetMethod("GetEnumerator")!;
        var values = (IEnumerator<int>)integers.Invoke(new int[] { 23 }, null)!;
        Console.WriteLine(values.MoveNext() && values.Current == 23);
        var flags = typeof(IEnumerable<Flag>).GetMethod("GetEnumerator")!;
        var enums = (IEnumerator<Flag>)flags.Invoke(new Flag[] { Flag.Set }, null)!;
        Console.WriteLine(enums.MoveNext() && enums.Current == Flag.Set);
        try { cat.Invoke(cats, new object[] { 0 }); }
        catch (TargetParameterCountException) { Console.WriteLine("arity"); }
        try { cat.Invoke(new Cat[1, 1], null); }
        catch (TargetException) { Console.WriteLine("rank"); }
        try { cat.Invoke(null, null); }
        catch (TargetException) { Console.WriteLine("null"); }
        try { cat.Invoke(new object[1], null); }
        catch (TargetException) { Console.WriteLine("type"); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Make<T>(T item) => new T[] { item };

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<T>(IEnumerator<T> invoke, Func<IEnumerator<T>> create, bool populated)
    {
        var first = create();
        var again = create();
        GC.Collect();
        Console.WriteLine(invoke.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(first.GetType() == invoke.GetType());
        Console.WriteLine(ReferenceEquals(first, again) == !populated);
        Console.WriteLine(create.Method.DeclaringType == typeof(IEnumerable<T>));
        Console.WriteLine((first.MoveNext() && first.Current is T) == populated);
        Console.WriteLine((again.MoveNext() && again.Current is T) == populated);
    }
}

class Animal;
sealed class Cat : Animal;
sealed class Packet;
sealed class MetadataOnly;
enum Flag : byte { Set = 19 }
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
