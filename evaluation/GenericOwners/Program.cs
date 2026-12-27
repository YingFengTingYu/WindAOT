using System.Reflection;
using System.Runtime.CompilerServices;

Factory[] factories = [new Scope<string>.Builder(), new Scope<object>.Builder(), new Scope<Guid>.Builder(),
    new Scope<int[]>.Builder(), new Scope<byte[]>.Builder(), new Scope<Node>.Builder()];
Type[] owners = [typeof(string), typeof(object), typeof(Guid), typeof(int[]), typeof(byte[]), typeof(Node)];
MethodInfo slot = typeof(Factory).GetMethod(nameof(Factory.Build))!.MakeGenericMethod(typeof(Node), typeof(Pair));
var input = new Item<Node, Pair>(new Node(3), new Pair(4, 5));
for (int i = 0; i < factories.Length; ++i)
{
    Factory factory = factories[i];
    if (factory.Outer<decimal>() != owners[i] || factory.Argument<Node>() != typeof(Node))
        throw new Exception("Type argument identity changed.");
    Func<Type> node = factory.Argument<Node>;
    Func<Type> text = factory.Argument<string>;
    Func<Type> array = factory.Argument<Node[]>;
    Func<Type> outer = factory.Outer<Node>;
    if (node == text || text == array || node.Method == text.Method ||
        node() != typeof(Node) || text() != typeof(string) || array() != typeof(Node[]) ||
        outer() != owners[i] || text.Method.DeclaringType != factory.GetType() ||
        text.Method.GetGenericArguments()[0] != typeof(string) ||
        (Type)node.Method.Invoke(factory, null)! != typeof(Node) ||
        (Type)outer.Method.Invoke(factory, null)! != owners[i])
        throw new Exception("A virtual method used another instantiation's dictionary.");
    if (factory.Second<int, string>(i) != typeof(string) || factory.Second<int, Node>(i) != typeof(Node)
        || factory.Second<Pair, Node[]>(new Pair(i, i + 1)) != typeof(Node[]))
        throw new Exception("Mixed signature and method argument identity changed.");
    if (factory.Owned<int>().GetType().GetGenericArguments()[0] != owners[i])
        throw new Exception("Constructor dependency crossed a declaring type.");
    if (factory.Next<int>() != 1 || factory.Next<byte>() != 2)
        throw new Exception("Static state crossed a declaring type.");
    Func<Item<Node, Pair>, object?, object> create = factory.Build<Node, Pair>;
    if (create.Method.DeclaringType != factory.GetType() || create.Method.GetGenericArguments()[1] != typeof(Pair))
        throw new Exception("Wrong closed method.");
    object[] via = [factory.Build(input, null), create(input, null), slot.Invoke(factory, [input, null])!,
        create.Method.Invoke(factory, [input, null])!];
    foreach (var result in via)
        if (result is not Box<Node, Pair> box || !ReferenceEquals(box.Item, input))
            throw new Exception("Wrong constructed object.");
    var pair = new Pair(i, i + 1);
    var old = factory.Exchange(ref pair, new Pair(40, 41));
    if (old.X != i || old.Y != i + 1 || pair.X != 40 || pair.Y != 41)
        throw new Exception("Struct ABI mismatch.");
    Console.WriteLine(factory.Build(new Item<string, int>("key", i), null) is Box<string, int> other
        ? other.Item.Right : -1);
}
foreach (var factory in factories)
    Console.WriteLine(factory.Next<decimal>());
Check(new Child<string>(), "value");
Check(new Child<Node>(), new Node(9));
IExchange boxed = new ValueExchange();
int counter = 9;
Console.WriteLine(boxed.Exchange(ref counter, 17));
Console.WriteLine(counter);

[MethodImpl(MethodImplOptions.NoInlining)]
static void Check<T>(Parent<T> receiver, T value) where T : class
{
    if (!ReferenceEquals(receiver.Pass<int>(value), value)) throw new Exception("Receiver signature mismatch.");
}

sealed class Node(int id) { public int Id = id; }
readonly record struct Pair(long X, long Y);
sealed class Item<T, U>(T left, U right)
{
    public readonly T Left = left;
    public readonly U Right = right;
}
sealed class Box<T, U>(Item<T, U> item) { public readonly Item<T, U> Item = item; }

abstract class Factory
{
    public abstract object Build<T, U>(Item<T, U> item, object? state);
    public abstract Type Outer<T>();
    public abstract Type Argument<T>();
    public abstract Type Second<T, U>(T input);
    public abstract object Owned<T>();
    public abstract int Next<T>();
    public abstract T Exchange<T>(ref T value, T next);
}

static class Scope<TOwner>
{
    public sealed class Builder : Factory
    {
        static int count;
        public override object Build<T, U>(Item<T, U> item, object? state) => new Box<T, U>(item);
        public override Type Outer<T>() => typeof(TOwner);
        public override Type Argument<T>() => typeof(T);
        public override Type Second<T, U>(T input) => typeof(U);
        public override object Owned<T>() => new Product<TOwner, T>();
        public override int Next<T>() => ++count;
        public override T Exchange<T>(ref T value, T next)
        {
            var old = value;
            value = next;
            return old;
        }
    }
}

sealed class Product<T, U>;
abstract class Parent<T> { public abstract T Pass<U>(T value); }
sealed class Child<T> : Parent<T> { public override T Pass<U>(T value) => value; }
interface IExchange { T Exchange<T>(ref T value, T next); }
readonly struct ValueExchange : IExchange
{
    public T Exchange<T>(ref T value, T next)
    {
        var old = value;
        value = next;
        return old;
    }
}
