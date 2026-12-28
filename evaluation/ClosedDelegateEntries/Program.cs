using System;
using System.Buffers;
using System.Runtime.CompilerServices;

sealed class Left;
sealed class Right;
sealed class Unused;
sealed class Envelope<T> where T : class
{
    public required T Item;
}

sealed class Owner<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Accept(object value) => value is T;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<object, bool> Bind() => Accept;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<object, bool> Cached() => static value => value is T;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Run(object value) => Cached()(value);
}

static class Binder<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<object, bool> Bind(Owner<T> target) => target.Accept;
}

// A grouped owner without a reached Bind must never acquire a new callback root.
sealed class Sparse<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public bool Test(object value) => value is T;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<object, bool> Bind() => Test;
}

class Fallback<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public virtual bool Test(object value) => false;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Func<object, bool> Virtual() => Test;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Check(object value) => value is T;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Func<object, bool> Static() => Check;
}

sealed class Derived<T> : Fallback<T>
{
    public override bool Test(object value) => value is T;

    // ldftn of a virtual method has a real slot but must keep the base body.
    public Func<object, bool> BindBase() => base.Test;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Matches<T>(object value) => value is T;

    static void Main()
    {
        var left = new Left();
        var right = new Right();
        var a = new Owner<Left>();
        var b = new Owner<Right>();
        var l = a.Bind();
        var r = b.Bind();
        if (!ReferenceEquals(l.Target, a) || !ReferenceEquals(r.Target, b) || l != a.Bind()
            || l == r || l.Method == r.Method || l.Method.DeclaringType != typeof(Owner<Left>)
            || r.Method.DeclaringType != typeof(Owner<Right>) || l.Method.Name != nameof(Owner<Left>.Accept)
            || !l(left) || l(right) || !r(right) || r(left)
            || !(bool)l.Method.Invoke(a, [left])! || (bool)r.Method.Invoke(b, [left])!)
            throw new Exception("The instance binding lost its target, address or method identity.");

        var lc = a.Cached();
        var rc = b.Cached();
        GC.Collect();
        if (!ReferenceEquals(lc, a.Cached()) || !ReferenceEquals(rc, b.Cached())
            || lc.Method.DeclaringType != lc.Target!.GetType() || rc.Method.DeclaringType != rc.Target!.GetType()
            || lc.Method == rc.Method || lc.Method.DeclaringType == rc.Method.DeclaringType
            || !(bool)lc.Method.Invoke(lc.Target, [left])! || (bool)rc.Method.Invoke(rc.Target, [left])!
            || !a.Run(left) || a.Run(right) || !b.Run(right) || b.Run(left))
            throw new Exception("A cached callback crossed an owner.");

        if (Binder<Left>.Bind(a) != l || Binder<Right>.Bind(b) != r)
            throw new Exception("Static binding lost its closed target.");
        try
        {
            _ = Binder<Left>.Bind(null!);
            throw new Exception("Accepted a null instance.");
        }
        catch (ArgumentException) { }

        var sparse = new Sparse<Left>().Bind();
        var second = new Sparse<Right>().Bind();
        GC.KeepAlive(new Sparse<Unused>());
        var derived = new Derived<Left>();
        var v = derived.Virtual();
        var s = Fallback<Right>.Static();
        if (!sparse(left) || sparse(right) || second(left) || !second(right)
            || sparse.Method == second.Method || !v(left) || v(right) || s(left) || !s(right))
            throw new Exception("A fallback changed its binding.");

        var direct = derived.BindBase();
        Func<object, bool> generic = Matches<Left>;
        Func<object, bool> other = Matches<Right>;
        Func<object, bool> again = new(Matches<Left>);
        GC.Collect();
        if (direct == v || direct(left) || direct.Method.DeclaringType != typeof(Fallback<Left>)
            || v.Method.DeclaringType != typeof(Derived<Left>) || direct.Method == v.Method
            || generic == other || generic != again || generic.GetHashCode() != again.GetHashCode()
            || generic.Method == other.Method || generic.Method.GetGenericArguments()[0] != typeof(Left)
            || other.Method.GetGenericArguments()[0] != typeof(Right)
            || !generic(left) || other(left) || !(bool)other.Method.Invoke(null, [right])!)
            throw new Exception("A direct, virtual or constructed method lost its identity.");

        CheckPool(left);
        CheckPool(right);
        CheckNestedPool(left);
        CheckNestedPool(right);
        // A live generic static and its pool instance do not imply a return.
        GC.KeepAlive(ArrayPool<Unused>.Shared);
        Console.WriteLine("closed delegate entries ok");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckPool<T>(T item) where T : class
    {
        var pool = ArrayPool<T>.Shared;
        var array = pool.Rent(5);
        array[0] = item;
        pool.Return(array, clearArray: true);
        array = pool.Rent(5);
        if (array.GetType() != typeof(T[]) || array[0] != null)
            throw new Exception("A pool changed its element type or retained a cleared reference.");
        pool.Return(array);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void CheckNestedPool<T>(T item) where T : class
    {
        var pool = ArrayPool<Envelope<T>>.Shared;
        var buffer = pool.Rent(3);
        buffer[0] = new Envelope<T> { Item = item };
        if (!ReferenceEquals(buffer[0].Item, item))
            throw new Exception("Nested pool item changed.");
        pool.Return(buffer, clearArray: true);
        buffer = pool.Rent(3);
        if (buffer.GetType() != typeof(Envelope<T>[]) || buffer[0] != null)
            throw new Exception("A nested pool reused another context.");
        pool.Return(buffer);
    }
}
