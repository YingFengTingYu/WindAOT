using System.Collections;
using System.Runtime.CompilerServices;

static class Program
{
    static void Main()
    {
        Cat[] cats = [new Cat()];
        Cat[][] nested = [cats];
        Box<Cat>[] boxes = [new Box<Cat>()];
        IRead<Cat>[] readers = [new Box<Cat>()];
        IRead<IRead<Cat>>[] deep = [new Box<IRead<Cat>>()];
        IWrite<IPet>[] writers = [new Sink<IPet>()];

        var pet = typeof(IEnumerable<IPet>).GetMethod("GetEnumerator")!;
        var jagged = typeof(IEnumerable<IPet[]>).GetMethod("GetEnumerator")!;
        var read = typeof(IEnumerable<IRead<IPet>>).GetMethod("GetEnumerator")!;
        var indirect = typeof(IEnumerable<IRead<IRead<IPet>>>).GetMethod("GetEnumerator")!;
        var write = typeof(IEnumerable<IWrite<Cat>>).GetMethod("GetEnumerator")!;
        Check(pet.Invoke(cats, null)!,
            (Func<IEnumerator<IPet>>)pet.CreateDelegate(typeof(Func<IEnumerator<IPet>>), cats));
        Check(jagged.Invoke(nested, null)!,
            (Func<IEnumerator<IPet[]>>)jagged.CreateDelegate(typeof(Func<IEnumerator<IPet[]>>), nested));
        Check(read.Invoke(boxes, null)!,
            (Func<IEnumerator<IRead<IPet>>>)read.CreateDelegate(typeof(Func<IEnumerator<IRead<IPet>>>), boxes));
        Check(read.Invoke(readers, null)!,
            (Func<IEnumerator<IRead<IPet>>>)read.CreateDelegate(typeof(Func<IEnumerator<IRead<IPet>>>), readers));
        Check(indirect.Invoke(deep, null)!,
            (Func<IEnumerator<IRead<IRead<IPet>>>>)indirect.CreateDelegate(typeof(Func<IEnumerator<IRead<IRead<IPet>>>>), deep));
        Check(write.Invoke(writers, null)!,
            (Func<IEnumerator<IWrite<Cat>>>)write.CreateDelegate(typeof(Func<IEnumerator<IWrite<Cat>>>), writers));

        var never = typeof(IEnumerable<IRead<Stone>>).GetMethod("GetEnumerator")!;
        var only = new Plain<IRead<Stone>>();
        Console.WriteLine(ReferenceEquals(only, never.Invoke(only, null)));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Check<T>(object invoke, Func<IEnumerator<T>> make)
    {
        var cursor = make();
        GC.Collect();
        Console.WriteLine(invoke is IEnumerator<T>);
        Console.WriteLine(invoke.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(cursor.GetType().GetGenericArguments()[0] == typeof(T));
        Console.WriteLine(make.Method.DeclaringType == typeof(IEnumerable<T>));
        Console.WriteLine(cursor.MoveNext() && cursor.Current is T);
    }
}

interface IPet;
interface IKitten : IPet;
sealed class Cat : IKitten;
sealed class Stone;
interface IRead<out T>;
interface IWrite<in T>;
sealed class Box<T> : IRead<T>;
sealed class Sink<T> : IWrite<T>;
sealed class Plain<T> : IEnumerable<T>, IEnumerator<T>
{
    public IEnumerator<T> GetEnumerator() => this;
    IEnumerator IEnumerable.GetEnumerator() => this;
    public bool MoveNext() => false;
    public void Reset() { }
    public void Dispose() { }
    public T Current => default!;
    object? IEnumerator.Current => Current;
}
