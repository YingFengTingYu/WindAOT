using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Leaf<T>;
sealed class A;
sealed class B;

interface IView
{
    Type Read();
}

sealed class Cell<T> : IView
{
    public static Cell<T>? Last;
    public T Value;

    public Cell(T value)
    {
        Value = value;
        Last = this;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Type Read() => typeof(Cell<T>);
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<T>(Cell<T> value, Type expected) where T : class
    {
        IView view = value;
        Func<Type> query = value.Read;
        RuntimeTypeHandle handle = expected.TypeHandle;
        if (!ReferenceEquals(value.GetType(), expected) || !ReferenceEquals(typeof(Cell<T>), expected)
            || !ReferenceEquals(Type.GetTypeFromHandle(handle), expected)
            || !ReferenceEquals(view.Read(), expected) || !ReferenceEquals(query(), expected)
            || !ReferenceEquals(typeof(Cell<>).MakeGenericType(typeof(T)), expected)
            || !ReferenceEquals(query.Method.DeclaringType, expected)
            || !ReferenceEquals(expected.GetGenericArguments()[0], typeof(T)))
            throw new Exception("Actual, constructed, and embedded types must agree.");
        FieldInfo last = expected.GetField("Last")!;
        if (!ReferenceEquals(Cell<T>.Last, value) || !ReferenceEquals(last.GetValue(null), value)
            || !ReferenceEquals(expected.GetField("Value")!.GetValue(value), value.Value))
            throw new Exception("A class handle selected the wrong field storage.");
    }

    static void Main()
    {
        var a = new Cell<Leaf<A>>(new());
        var b = new Cell<Leaf<B>>(new());
        var c = new Cell<Leaf<Leaf<B>>>(new());
        var d = new Cell<Leaf<A>[]>([new()]);
        var e = new Cell<Cell<Leaf<A>>>(a);
        var f = new Cell<Dictionary<string, Leaf<B>>>(new());
        GC.Collect();
        Check(a, typeof(Cell<Leaf<A>>));
        Check(b, typeof(Cell<Leaf<B>>));
        Check(c, typeof(Cell<Leaf<Leaf<B>>>));
        Check(d, typeof(Cell<Leaf<A>[]>));
        Check(e, typeof(Cell<Cell<Leaf<A>>>));
        Check(f, typeof(Cell<Dictionary<string, Leaf<B>>>));
        if (a.GetType() == b.GetType() || a.GetType().TypeHandle.Equals(c.GetType().TypeHandle)
            || a.GetType().TypeHandle.Value == d.GetType().TypeHandle.Value)
            throw new Exception("Distinct generic classes acquired the same handle.");
        Console.WriteLine("type handle tables passed");
    }
}
