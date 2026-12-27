using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;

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

sealed class Factory<T>
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Make() => new Item<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public Base Rare() => new Wrapper<T>();
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Dispatch(Base value) => value.Read();

    static void Main()
    {
        var first = new Factory<First>();
        var second = new Factory<Second>();
        var a = first.Make();
        var b = second.Make();
        if (a.GetType() != typeof(Item<First>) || b.GetType() != typeof(Item<Second>)
            || Dispatch(a) != 1 || Dispatch(b) != 1 || Dispatch(first.Make()) != 2)
            throw new Exception("Shared allocation lost the owner or static storage.");

        // A metadata handle for Wrapper<Second> is required, but nothing
        // constructs it. A virtual slot and a live sibling must not change that.
        var rare = first.Rare();
        if (rare.GetType() != typeof(Wrapper<First>) || rare.GetType() == typeof(Wrapper<Second>)
            || Dispatch(rare) != 17)
            throw new Exception("A cold allocation affected a live call.");
        Console.WriteLine("generic construction passed");
    }
}
