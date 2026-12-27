using System.Collections;
using System.Runtime.CompilerServices;

static class Program
{
    static void Main()
    {
        Probe<Cat>([new Cat(), new Cat()]);
        Probe<Dog>([new Dog(), new Dog()]);
        Probe<Bird>([new Bird(), new Bird()]);
        Probe<string>(["alpha", "beta"]);
        Probe<string[]>([["a"], ["b"]]);
        Probe<Cat[]>([[new Cat()], [new Cat()]]);
        Probe<int[]>([[7], [11]]);
        Probe<Alpha>([Alpha.A, Alpha.B]);
        Probe<Beta>([Beta.B, Beta.A]);
        Probe<Pair<Cat>>([new(new Cat(), 2), new(new Cat(), 3)]);
        Probe<Pair<Dog>>([new(new Dog(), 5), new(new Dog(), 7)]);

        object cats = new Cat[] { new Cat(), new Cat() };
        object strings = new string[] { "left", "right" };
        Variant<Animal>(cats);
        Variant<object>(strings);
        Variant<object>(new Cat[][] { [new Cat()] });
        Dynamic(typeof(Cat));
        Dynamic(typeof(Unstamped));
        var created = Array.CreateInstance(typeof(Beta), 2);
        ((IList)created)[1] = Beta.A;
        Console.WriteLine(((IList)created)[1] is Beta);

        IList<Cat> source = (IList<Cat>)cats;
        Func<Cat, int> index = source.IndexOf;
        Console.WriteLine(index(source[1]));
        Console.WriteLine(index.Method.GetGenericArguments()[0] == typeof(object));
        Console.WriteLine(ReferenceEquals(index.Target, source));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IEnumerator<T> Escape<T>(IEnumerable<T> values) => values.GetEnumerator();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Probe<T>(T[] values)
    {
        var source = (IList<T>)(object)values;
        IList raw = (IList)(object)values;
        var first = Escape<T>(source);
        var second = Escape<T>(source);
        var plain = ((IEnumerable)raw).GetEnumerator();
        GC.Collect();
        Console.WriteLine(first.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(first.MoveNext() && first.MoveNext() && second.MoveNext() && plain.MoveNext());
        Console.WriteLine(first.Current is T && second.Current is T && plain.Current is T);
        Console.WriteLine(!ReferenceEquals(first, second) && !first.MoveNext() && second.MoveNext());
        Console.WriteLine(raw.IsFixedSize && !raw.IsReadOnly && source.IsReadOnly);
        raw[0] = raw[1];
        Console.WriteLine(raw[0] is T && source[0] is T && ((IReadOnlyList<T>)source)[0] is T);
        T[] copy = new T[2];
        source.CopyTo(copy, 0);
        Console.WriteLine(copy[1] is T && source.Count == 2);
        try { raw.RemoveAt(0); } catch (NotSupportedException) { Console.WriteLine("fixed"); }
        try { _ = source[2]; } catch (ArgumentOutOfRangeException ex) { Console.WriteLine(ex.ParamName); }
        try { _ = raw[2]; } catch (IndexOutOfRangeException) { Console.WriteLine("range"); }
        first.Dispose();
        second.Dispose();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Variant<T>(object source)
    {
        var list = (IList<T>)source;
        var cursor = Escape<T>(list);
        Console.WriteLine(list[0] is T && cursor.MoveNext() && cursor.Current is T);
        var reader = (IReadOnlyList<T>)source;
        Console.WriteLine(reader[0] is T);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Dynamic(Type element)
    {
        var source = Array.CreateInstance(element, 1);
        var iter = ((IEnumerable)source).GetEnumerator();
        Console.WriteLine(source.GetType().GetElementType() == element);
        Console.WriteLine(iter.MoveNext() && iter.Current == null);
    }
}
class Animal;
sealed class Cat : Animal;
sealed class Dog : Animal;
sealed class Bird : Animal;
sealed class Unstamped;
enum Alpha { A = 1, B = 2 }
enum Beta { A = 3, B = 4 }
readonly struct Pair<T>(T item, int number)
{
    public readonly T Item = item;
    public readonly int Number = number;
}
