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

    static void Main()
    {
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
