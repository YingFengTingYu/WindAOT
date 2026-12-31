using System.Runtime.CompilerServices;

interface IConsumer<in T>
{
    int Read() => 1;
    int Read(T item) => 2;
}

interface ISource<out T>
{
    string Name() => typeof(T).Name;
}

sealed class Consumer : IConsumer<string>, IConsumer<object>
{
    int IConsumer<object>.Read() => 3;
    int IConsumer<object>.Read(object item) => 4;
    int IConsumer<string>.Read(string item) => 5;
}

class Parent : IConsumer<string>
{
    int IConsumer<string>.Read() => 6;
}

sealed class Child : Parent, IConsumer<object>
{
    int IConsumer<object>.Read() => 7;
}

sealed class Source : ISource<object>, ISource<string>
{
    string ISource<string>.Name() => "derived";
}

sealed class Unrelated : IConsumer<int>, IConsumer<object>
{
    int IConsumer<object>.Read() => 8;
}

sealed class DefaultOnly : ISource<object>, ISource<string>;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(IConsumer<string> consumer) => consumer.Read();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Name(ISource<object> source) => source.Name();

    static int Main()
    {
        var c = new Consumer();
        if (Read(c) != 3 || ((IConsumer<Exception>)c).Read() != 3)
            throw new Exception("Variant class implementation");
        if (((IConsumer<object>)c).Read(c) != 4 || ((IConsumer<string>)c).Read("") != 5)
            throw new Exception("Exact implementation and overload priority");
        Func<int> read = ((IConsumer<string>)c).Read;
        if (read() != 3)
            throw new Exception("Closed interface delegate");
        if (Read(new Parent()) != 6 || Read(new Child()) != 7)
            throw new Exception("Derived variant precedes inherited exact");
        if (Name(new Source()) != "derived" || Name(new DefaultOnly()) != "Object")
            throw new Exception("Covariance and exact default");
        if (((IConsumer<int>)new Unrelated()).Read() != 1)
            throw new Exception("Value type variance");
        Console.WriteLine("PASS instance interface variance");
        return 100;
    }
}
