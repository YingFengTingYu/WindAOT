using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;
sealed class Third;

abstract class Base
{
    internal abstract int Read();
}

sealed class Item<T> : Base
{
    private static int _created;
    private readonly int _id = ++_created;
    internal override int Read() => _id;
}

sealed class Wrapper<T> : Base
{
    internal override int Read() => 17;
}

sealed class Pair<T> : Base
{
    internal override int Read() => 23;
}

sealed class Other<T> : Base
{
    internal override int Read() => 29;
}

sealed class Conditional<T> : Base
{
    internal override int Read() => 31;
}

sealed class Factory<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Make() => new Item<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Rare() => new Wrapper<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Relay() => Rare();

    // The two methods use the same constructor token, on different instances.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Left() => new Pair<T>();
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Right() => new Pair<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Mixed() => new Other<T>();
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Redirect(Factory<T> receiver) => receiver.Mixed();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base FromBranch() => new Conditional<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Choose(bool own, Factory<T>? other)
    {
        if (other == null) throw new ArgumentNullException(nameof(other));
        // The stack join proves non-null on one predecessor and 'this' on
        // the other. It cannot certify identity on both paths.
        return (own ? this : other).FromBranch();
    }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Dispatch(Base value) => value.Read();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static T At<T>(IList<T> items, int index) => items[index];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object? AtUntyped(System.Collections.IList items, int index) => items[index];

    static void Lists()
    {
        var a = new First();
        var b = new Second();
        IReadOnlyList<First> many = [new First(), a];
        IReadOnlyList<Second> one = [b];
        var source = (IList<First>)many;
        var wrapped = new System.Collections.ObjectModel.ReadOnlyCollection<First>(source);
        if (!ReferenceEquals(At(source, 1), a) || !ReferenceEquals(At((IList<Second>)one, 0), b)
            || !ReferenceEquals(AtUntyped(wrapped, 1), a))
            throw new Exception("An indexer lost its concrete receiver.");
        // Arrays admit a covariant collection cast. Ordinary implementations
        // of the invariant IList<T> interface do not acquire that conversion.
        object array = new First[] { a };
        if (!ReferenceEquals(At((IList<object>)array, 0), a)
            || many is IList<object> || one is IList<object>)
            throw new Exception("An array rule escaped into ordinary interface dispatch.");
    }

    static void Main()
    {
        Lists();
        var first = new Factory<First>();
        var second = new Factory<Second>();
        var third = new Factory<Third>();
        var a = first.Make();
        var b = second.Make();
        if (a.GetType() != typeof(Item<First>) || b.GetType() != typeof(Item<Second>)
            || Dispatch(a) != 1 || Dispatch(b) != 1 || Dispatch(first.Make()) != 2 || Dispatch(third.Make()) != 1)
            throw new Exception("Shared allocation lost the owner or static storage.");

        // A metadata handle for Wrapper<Second> is required, but nothing
        // constructs it. A virtual slot and a live sibling must not change that.
        var rare = first.Relay();
        if (rare.GetType() != typeof(Wrapper<First>) || rare.GetType() == typeof(Wrapper<Second>)
            || third.Relay().GetType() != typeof(Wrapper<Third>) || Dispatch(rare) != 17)
            throw new Exception("A cold allocation affected a live call.");
        if (first.Left().GetType() != typeof(Pair<First>) || second.Right().GetType() != typeof(Pair<Second>)
            || Dispatch(first.Left()) != 23 || Dispatch(second.Right()) != 23)
            throw new Exception("Two readers of a constructor token disagreed.");
        if (Dispatch(first.Redirect(new Factory<First>())) != 29 ||
            second.Redirect(new Factory<Second>()).GetType() != typeof(Other<Second>))
            throw new Exception("A call through another receiver changed.");
        if (Dispatch(first.Choose(true, first)) != 31 ||
            second.Choose(false, new Factory<Second>()).GetType() != typeof(Conditional<Second>))
            throw new Exception("A merged receiver changed.");
        Console.WriteLine("generic construction passed");
    }
}
