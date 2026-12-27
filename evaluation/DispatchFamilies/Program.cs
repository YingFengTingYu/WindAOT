using System.Runtime.CompilerServices;

var dual = new Dual();
Report<string>(dual, "sample");
Report<int>(dual, 17);
Report<byte>(new Single<byte>(50), 7);
Report<object>(new Single<object>(60), new object());
Console.WriteLine(Call(new IntReader(), 11));
Console.WriteLine(Call(new WordReader(), "abcd"));
Console.WriteLine(Call(new LongReader(), 31L));
Console.WriteLine(Produce(new Producer<Leaf>(new Leaf())));
Console.WriteLine(Consume(new Consumer<Root>()));
Console.WriteLine(ConsumeValue(new IntConsumer()));
Console.WriteLine(Produce(new Many()));
Console.WriteLine(Produce(new Producer<Branch>(new Twig())));
Console.WriteLine(Produce(new Producer<Twig>(new Twig())));
Console.WriteLine(Nested(new Producer<IFactory<Leaf>>(new Producer<Leaf>(new Leaf()))));
Console.WriteLine(Exact(new Producer<int>(44)));
Console.WriteLine(Exact(new Producer<Leaf>(new Leaf())).Value);
IList<object> array = (IList<object>)(object)new string[] { "covariant" };
Console.WriteLine(array[0]);
Console.WriteLine(((ICollection<object>)array).Count);
Console.WriteLine(First<string>(new string[] { "sealed" }));
Console.WriteLine(First<int>(new int[] { 42 }));
Console.WriteLine(First<Leaf>(new Leaf[] { new Leaf() }).Value);
Console.WriteLine(First<Root>((IList<Root>)(object)new Leaf[] { new Leaf() }).Value);
Console.WriteLine(First<Leaf>(new List<Leaf> { new Leaf() }).Value);
Console.WriteLine(Enumerate(new string[] { "erased" }));
Console.WriteLine(Enumerate(new List<string> { "concrete" }));
Inspect<int>(new int[] { 1, 2 });
Inspect<string>(new string[] { "a", "b" });
Inspect<string[]>(new string[][] { ["x"], ["y"] });
Inspect<object>((IList<object>)(object)new string[] { "a", "b" });
Inspect<string>(new List<string> { "a", "b" });

[MethodImpl(MethodImplOptions.NoInlining)]
static void Inspect<T>(IList<T> source)
{
    Func<T, int> index = source.IndexOf;
    Func<IEnumerator<T>> enumerate = source.GetEnumerator;
    var args = index.Method.GetGenericArguments();
    var enumArgs = enumerate.Method.GetGenericArguments();
    Console.WriteLine(index(source[1]));
    Console.WriteLine(index.Method.DeclaringType!.Name);
    Console.WriteLine(args.Length == 0 ? "none" : args[0].Name);
    Console.WriteLine(enumArgs.Length == 0 ? "none" : enumArgs[0].Name);
    using var iter = enumerate();
    Console.WriteLine(iter.MoveNext());
}

[MethodImpl(MethodImplOptions.NoInlining)]
static T Exact<T>(IFactory<T> source) => source.Create();

[MethodImpl(MethodImplOptions.NoInlining)]
static T First<T>(IList<T> values) => values.Count == 1 ? values[0] : throw new Exception();

[MethodImpl(MethodImplOptions.NoInlining)]
static string Enumerate(IEnumerable<string> values)
{
    using var iter = values.GetEnumerator();
    return iter.MoveNext() ? iter.Current : throw new Exception();
}

[MethodImpl(MethodImplOptions.NoInlining)]
static void Report<T>(IInvariant<T> instance, T value)
{
    Console.WriteLine(instance.Read(value));
    Console.WriteLine(instance.With<byte>(value, 1));
}

[MethodImpl(MethodImplOptions.NoInlining)]
static int Call<T>(Reader<T> reader, T value) => reader.Read(value);

[MethodImpl(MethodImplOptions.NoInlining)]
static int Produce(IFactory<Root> producer) => producer.Create().Value;

[MethodImpl(MethodImplOptions.NoInlining)]
static int Consume(IConsumer<Leaf> consumer) => consumer.Accept(new Leaf());

[MethodImpl(MethodImplOptions.NoInlining)]
static int ConsumeValue(IConsumer<int> consumer) => consumer.Accept(27);

[MethodImpl(MethodImplOptions.NoInlining)]
static int Nested(IFactory<IFactory<Root>> source) => source.Create().Create().Value;

interface IInvariant<T>
{
    int Read(T value);
    int With<U>(T value, U tag);
}
sealed class Dual : IInvariant<int>, IInvariant<string>
{
    int IInvariant<int>.Read(int value) => value;
    int IInvariant<string>.Read(string value) => value.Length;
    int IInvariant<int>.With<U>(int value, U tag) => 100 + value;
    int IInvariant<string>.With<U>(string value, U tag) => 200 + value.Length;
}
sealed class Single<T>(int offset) : IInvariant<T>
{
    public int Read(T value) => offset;
    public int With<U>(T value, U tag) => offset + 1;
}
abstract class Reader<T> { public abstract int Read(T input); }
sealed class IntReader : Reader<int> { public override int Read(int input) => input + 3; }
sealed class WordReader : Reader<string> { public override int Read(string input) => input.Length; }
sealed class LongReader : Reader<long> { public override int Read(long input) => (int)input + 2; }
class Root { public virtual int Value => 9; }
sealed class Leaf : Root { public override int Value => 73; }
class Branch : Root { public override int Value => 82; }
sealed class Twig : Branch { public override int Value => 93; }
interface IFactory<out T> { T Create(); }
interface IConsumer<in T> { int Accept(T value); }
sealed class IntConsumer : IConsumer<int> { public int Accept(int value) => value; }
// One receiver enters both the covariant base and the opaque-object index.
// Only the Leaf instantiation satisfies the request for IFactory<Root>.
sealed class Many : IFactory<object>, IFactory<Leaf>
{
    object IFactory<object>.Create() => new object();
    Leaf IFactory<Leaf>.Create() => new Leaf();
}
sealed class Producer<T>(T value) : IFactory<T> { public T Create() => value; }
sealed class Consumer<T> : IConsumer<T> where T : Root { public int Accept(T value) => value.Value; }
