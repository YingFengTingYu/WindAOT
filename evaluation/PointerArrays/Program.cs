using System.Collections;
using System.Runtime.CompilerServices;

unsafe class Program
{
    static void Main()
    {
        var ptrs = new int*[3];
        var row = new int*[][] { ptrs };
        Console.WriteLine(ptrs.GetType().GetElementType() == typeof(int*));
        Console.WriteLine(row.GetType() == typeof(int*[][]));
        Console.WriteLine(((ICollection)ptrs).Count);
        Console.WriteLine(((IList)ptrs).IsFixedSize);
        Console.WriteLine(((IList)row).Count);
        Probe((IList)new string[] { "a", "b" });
        Probe((IList)new object[] { 1, 2 });
        Probe((IList)new string[][] { ["x"], ["y"] });
        Probe((IList)Array.CreateInstance(typeof(Leaf), 3));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Probe(IList source)
    {
        var iter = source.GetEnumerator();
        Console.WriteLine(source.IsFixedSize);
        Console.WriteLine(iter.MoveNext());
        Console.WriteLine(ReferenceEquals(iter.Current, source[0]));
    }
}
sealed class Leaf;
