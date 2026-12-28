using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Leaf<T>;
sealed class A;
sealed class B;
sealed class UnnestedReferenceArgumentWithLongName;

class Releasable<T>
{
    public static int Released;
    ~Releasable() => ++Released;
}

sealed class Derived<T> : Releasable<T>;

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

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T[] Empty() => Array.Empty<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Cell<T>? Current() => Last;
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
        if (!ReferenceEquals(Cell<T>.Last, value) || !ReferenceEquals(Cell<T>.Current(), value)
            || !ReferenceEquals(last.GetValue(null), value)
            || !ReferenceEquals(expected.GetField("Value")!.GetValue(value), value.Value))
            throw new Exception("A class handle selected the wrong field storage.");
        if (Cell<T>.Empty().GetType() != typeof(T[]) || !ReferenceEquals(Array.Empty<T>(), Cell<T>.Empty()))
            throw new Exception("The forwarded class dictionary selected another element.");
    }

    static void Main()
    {
        var a = new Cell<Leaf<A>>(new());
        var b = new Cell<Leaf<B>>(new());
        var c = new Cell<Leaf<Leaf<B>>>(new());
        var d = new Cell<Leaf<A>[]>([new()]);
        var e = new Cell<Cell<Leaf<A>>>(a);
        var f = new Cell<Dictionary<string, Leaf<B>>>(new());
        var plain = new Cell<UnnestedReferenceArgumentWithLongName>(new());
        GC.Collect();
        Check(a, typeof(Cell<Leaf<A>>));
        Check(b, typeof(Cell<Leaf<B>>));
        Check(c, typeof(Cell<Leaf<Leaf<B>>>));
        Check(d, typeof(Cell<Leaf<A>[]>));
        Check(e, typeof(Cell<Cell<Leaf<A>>>));
        Check(f, typeof(Cell<Dictionary<string, Leaf<B>>>));
        Check(plain, typeof(Cell<UnnestedReferenceArgumentWithLongName>));
        if (a.GetType() == b.GetType() || a.GetType().TypeHandle.Equals(c.GetType().TypeHandle)
            || a.GetType().TypeHandle.Value == d.GetType().TypeHandle.Value)
            throw new Exception("Distinct generic classes acquired the same handle.");
        var owner = new Releasable<Leaf<A>>();
        var derived = new Derived<Leaf<B>>();
        // Avoid relying on GC timing. Invoke the virtual slot on both the
        // declaring class and an inheriting class after suppressing finalization.
        GC.SuppressFinalize(owner);
        GC.SuppressFinalize(derived);
        var finalize = typeof(object).GetMethod("Finalize", BindingFlags.NonPublic | BindingFlags.Instance)!;
        finalize.Invoke(owner, null);
        if (Releasable<Leaf<A>>.Released != 1 || Releasable<Leaf<B>>.Released != 0)
            throw new Exception("Wrong finalizer owner.");
        finalize.Invoke(derived, null);
        if (Releasable<Leaf<B>>.Released != 1 || derived.GetType() != typeof(Derived<Leaf<B>>))
            throw new Exception("Inherited finalizer lost its receiver.");
        Console.WriteLine("type handle tables passed");
    }
}
