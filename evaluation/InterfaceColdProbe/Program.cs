using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    static void Main()
    {
        IScore inherited = new Leaf();
        IScore remapped = new Remap();
        IScore boxed = new Counter();
        IScore specialized = new Special();
        Exercise("inherited", inherited, typeof(ScoreBase), typeof(IScore));
        Exercise("remapped", remapped, typeof(Remap), typeof(IScore));
        Exercise("boxed", boxed, typeof(Counter), typeof(IScore));
        Exercise("default override", specialized, typeof(Special), typeof(IExtra));
        Exercise("generic class", new Generic<string>(), typeof(Generic<string>), typeof(IScore));
        Exercise("generic class", new Generic<object>(), typeof(Generic<object>), typeof(IScore));

        ILeft first = new DoubleSlot();
        IRight second = (IRight)first;
        Func<int, int> left = first.Evaluate, right = second.Evaluate;
        Console.WriteLine(left(8) + right(9));
        Console.WriteLine(left.Method.Name);
        Console.WriteLine(right.Method.Name);
        Console.WriteLine(left.Method.MetadataToken != right.Method.MetadataToken);
        Console.WriteLine(left != right);
        Console.WriteLine(left.Method.DeclaringType == typeof(DoubleSlot));

        IFactory<Animal> variant = new Factory<Cat>(new Cat());
        Func<Animal> create = variant.Create;
        Console.WriteLine(create() is Cat);
        Console.WriteLine(create.Method.DeclaringType == typeof(Factory<Cat>));
        Console.WriteLine(create.Method.ReturnType == typeof(Cat));
        ISink<Cat> sink = new Consumer<Animal>();
        Func<Cat, int> accept = sink.Accept;
        Console.WriteLine(accept(new Cat()));
        Console.WriteLine(accept.Method.DeclaringType == typeof(Consumer<Animal>));
        Console.WriteLine(accept.Method.GetParameters()[0].ParameterType == typeof(Animal));

        Arrays<int>(new int[] { 1, 2 });
        Arrays<string>(new string[] { "one", "two" });
        Arrays<string[]>(new string[][] { ["a"], ["b"] });
        Arrays<object>((IList<object>)(object)new string[] { "a", "b" });

        var crash = typeof(IScore).GetMethod(nameof(IScore.Throw))!;
        try
        {
            crash.Invoke(remapped, null);
            throw new Exception("Expected target exception.");
        }
        catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException)
        {
            Console.WriteLine(error.InnerException.Message);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Exercise(string label, IScore receiver, Type selected, Type defaultOwner)
    {
        Console.WriteLine(label);
        Func<int, int> score = receiver.Score;
        Func<int, int> bump = receiver.Bump;
        Console.WriteLine(score(4));
        Console.WriteLine(score.Method.DeclaringType == selected);
        Console.WriteLine(score.Method.Name);
        Console.WriteLine(score.Method.Invoke(receiver, [5]));
        Console.WriteLine(bump(6));
        Console.WriteLine(bump.Method.DeclaringType == defaultOwner);
        Console.WriteLine(bump.Method.Name);
        MethodInfo slot = typeof(IScore).GetMethod(nameof(IScore.Score))!;
        Func<int, int> bound = slot.CreateDelegate<Func<int, int>>(receiver);
        Console.WriteLine(slot.Invoke(receiver, [7]));
        Console.WriteLine(bound(8));
        Console.WriteLine(bound.Method.DeclaringType == selected);
        Console.WriteLine(bound.Method.MetadataToken == score.Method.MetadataToken);
        Console.WriteLine(ReferenceEquals(receiver, score.Target));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Arrays<T>(IList<T> source)
    {
        Func<T, int> index = source.IndexOf;
        Func<IEnumerator<T>> enumerate = source.GetEnumerator;
        Console.WriteLine(index(source[1]));
        Console.WriteLine(index.Method.GetGenericArguments()[0].Name);
        Console.WriteLine(enumerate.Method.GetGenericArguments()[0].Name);
        using var iter = enumerate();
        Console.WriteLine(iter.MoveNext());
    }
}

interface IMarker { }
interface IScore : IMarker
{
    int Score(int value);
    int Bump(int value) => 10 + Score(value);
    void Throw() => throw new InvalidOperationException("default");
}
interface IExtra : IScore { int IScore.Bump(int value) => 20 + Score(value); }
abstract class Level : IScore { public abstract int Score(int value); }
class ScoreBase : Level { public override int Score(int value) => value + 1; }
sealed class Leaf : ScoreBase;
sealed class Remap : ScoreBase, IScore
{
    int IScore.Score(int value) => value + 2;
    void IScore.Throw() => throw new InvalidOperationException("selected");
}
struct Counter : IScore
{
    int _count;
    public int Score(int value) => value + ++_count;
}
sealed class Special : IExtra { public int Score(int value) => value + 4; }
sealed class Generic<T> : IScore { public int Score(int value) => value + 5; }

interface ILeft { int Evaluate(int x); }
interface IRight { int Evaluate(int x); }
sealed class DoubleSlot : ILeft, IRight
{
    int ILeft.Evaluate(int x) => x + 1;
    int IRight.Evaluate(int x) => x + 1;
}
class Animal;
sealed class Cat : Animal;
interface IFactory<out T> { T Create(); }
sealed class Factory<T>(T value) : IFactory<T> { public T Create() => value; }
interface ISink<in T> { int Accept(T value); }
sealed class Consumer<T> : ISink<T> { public int Accept(T value) => value is Cat ? 17 : -1; }
