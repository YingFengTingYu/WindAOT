using System.Collections;
using System.Runtime.CompilerServices;

class BaseNode { }
sealed class Leaf : BaseNode { }

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static IEnumerator<T> Escape<T>(IEnumerable<T> source) => source.GetEnumerator();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<IEnumerator<T>> Capture<T>(IEnumerable<T> source) => source.GetEnumerator;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IEnumerator<T> Constrained<T, S>(S source) where S : IEnumerable<T> => source.GetEnumerator();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Iterate<T>(IEnumerable<T> input)
    {
        var first = Escape(input);
        var second = Constrained<T,IEnumerable<T>>(input);
        var call = Capture(input);
        var bound = call();
        GC.Collect();
        Console.WriteLine(typeof(T).Name);
        Console.WriteLine(first.GetType().Name);
        Console.WriteLine(first.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(ReferenceEquals(call.Target, input));
        Console.WriteLine(bound.GetType() == first.GetType());
        Console.WriteLine(second.GetType() == first.GetType());
        Console.WriteLine(ReferenceEquals(first, second));
        Console.WriteLine(ReferenceEquals(first, bound));
        Console.WriteLine(ReferenceEquals(bound, call()));
        Console.WriteLine(first.MoveNext() && first.Current is T);
        Console.WriteLine(second.MoveNext() && second.Current is T);
        Console.WriteLine(bound.MoveNext() && bound.Current is T);
        Console.WriteLine(call.Method.Name);
        first.Dispose(); second.Dispose(); bound.Dispose();
    }

    static void Main()
    {
        string[] strings = ["value"];
        var leaves = new[] { new Leaf() };
        Iterate<string>(strings);
        Iterate<object>(strings);
        Iterate<Leaf>(leaves);
        Iterate<BaseNode>(leaves);
        Iterate<object>(leaves);
        Iterate<object[]>(new string[][] { strings });
        Iterate<Array>(new int[][] { [2, 3] });
        Iterate<int>(new[] { -1 });
        Iterate<string>(Array.Empty<string>());
        Iterate<object>(Array.Empty<string>());
        Iterate<Leaf>(Array.Empty<Leaf>());
        Iterate<BaseNode>(Array.Empty<Leaf>());
        Iterate<int>(Array.Empty<int>());
        Iterate<string>(new List<string>(strings));
    }
}
