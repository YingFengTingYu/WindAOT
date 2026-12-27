using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Read(ISource<Base[]> x) => x.Get()[0].Id + x.Get(5)[0].Id;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadMatrix(ISource<Base[,]> x) => x.Get()[0, 0].Id;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadNested(ISource<Base[][]> x) => x.Get()[0][0].Id;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int ReadList(IList<Base[]> x) => x[0][0].Id;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static uint ReadUnsigned(ISource<uint[]> x) => x.Get()[0];

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Consume(ISink<Leaf[]> x) => x.Count([new Leaf()]);

    static void Main()
    {
        // These closed owners belong to the same interface family but none
        // can produce an array. One more receiver arrives after the first call.
        GC.KeepAlive(new Source<string>("other"));
        GC.KeepAlive(new Source<Base>(new Base()));
        GC.KeepAlive(new Source<int>(4));
        GC.KeepAlive(new Source<Func<Base>>(() => new Leaf()));
        Console.WriteLine(Read(new Source<Leaf[]>([new Leaf()])));
        Console.WriteLine(Read(new Mixed()));
        Console.WriteLine(Read(new Source<Base[]>([new Base()])));
        Console.WriteLine(ReadMatrix(new Source<Leaf[,]>(new Leaf[,] { { new Leaf() } })));
        Console.WriteLine(ReadNested(new Source<Leaf[][]>([[new Leaf()]])));
        Console.WriteLine(ReadList((IList<Base[]>)(object)new Leaf[][] { [new Leaf()] }));
        Console.WriteLine(ReadUnsigned((ISource<uint[]>)(object)new Source<int[]>([-1])));
        Console.WriteLine(ReadUnsigned((ISource<uint[]>)(object)new Source<Code[]>([Code.Only])));
        // Contravariance must keep accepting non-array reference arguments.
        Console.WriteLine(Consume(new AnySink()));
    }
}

enum Code : uint { Only = 27 }
class Base { public virtual int Id => 11; }
sealed class Leaf : Base { public override int Id => 37; }

interface ISource<out T>
{
    T Get();
    T Get<U>(U tag);
}

sealed class Source<T>(T value) : ISource<T>
{
    public T Get() => value;
    public T Get<U>(U tag) => value;
}

sealed class Mixed : ISource<object>, ISource<Leaf[]>
{
    object ISource<object>.Get() => throw new InvalidOperationException();
    object ISource<object>.Get<U>(U tag) => throw new InvalidOperationException();
    Leaf[] ISource<Leaf[]>.Get() => [new Leaf()];
    Leaf[] ISource<Leaf[]>.Get<U>(U tag) => [new Leaf()];
}

interface ISink<in T> { int Count(T item); }
sealed class AnySink : ISink<object>
{
    public int Count(object item) => ((Array)item).Length;
}
