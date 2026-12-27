using System.Collections;
using System.Runtime.CompilerServices;

interface IShape<T> where T : IShape<T>
{
    static abstract int Measure(T value);
}

sealed class Square(int side) : IShape<Square>
{
    public int Side => side;
    public static int Measure(Square value) => value.Side * value.Side;
}

sealed class Triangle(int width) : IShape<Triangle>
{
    public int Width => width;
    public static int Measure(Triangle value) => 2 * value.Width;
}

sealed class Unmeasured(int height) : IShape<Unmeasured>
{
    public int Height => height;
    public static int Measure(Unmeasured value) => 3 * value.Height;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Invoke<T>(T value) where T : IShape<T> => T.Measure(value);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static IReadOnlyList<T> Wrap<T>(T a, T b, T c) => [a, b, c];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check(IList list, object item)
    {
        if (list.IndexOf(item) != 1 || !list.IsFixedSize || !list.IsReadOnly)
            throw new Exception("Wrong non-generic dispatch");
        object[] copy = new object[5];
        ((ICollection)list).CopyTo(copy, 1);
        if (!item.Equals(copy[2]) || copy[0] != null || copy[4] != null)
            throw new Exception("Wrong copy");
        int caught = 0;
        try { list.Insert(0, item); } catch (NotSupportedException) { caught++; }
        try { list.Clear(); } catch (NotSupportedException) { caught++; }
        if (caught != 2 || list.Count != 3) throw new Exception("Wrong read-only operations");
        Console.WriteLine(copy[2]);
    }

    static void Main()
    {
        var square = new Square(7);
        var other = new Unmeasured(3);
        var triangle = new Triangle(5);
        // The third receiver is constructed, but its constrained slot is unused.
        if (Invoke(square) != 49 || Invoke(triangle) != 10 || other.Height != 3)
            throw new Exception("Wrong constrained dispatch");
        Check((IList)Wrap(2, 3, 4), 3);
        Check((IList)Wrap("one", "two", "three"), "two");
        Check((IList)Wrap(1L, 2L, 3L), 2L);
        Console.WriteLine("dispatch ok");
    }
}
