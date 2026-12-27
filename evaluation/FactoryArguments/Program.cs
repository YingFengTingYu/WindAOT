using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using D = System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes;

// No closed factory appears in the input. Only the concrete arguments reaching
// a reflection site determine which classes can be activated.
static class Program
{
    static void Main()
    {
        Func<Type, Factory> fromArray = static array =>
        {
            var closed = typeof(ArrayFactory<>).MakeGenericType(array.GetElementType()!);
            return (Factory)Activator.CreateInstance(closed)!;
        };
        Check(fromArray(typeof(string[])), new[] { "a", "b", "c" }, typeof(string), 3);

        Func<Type, Factory> fromSequence = static source =>
        {
            foreach (var contract in source.GetInterfaces())
            {
                if (contract.IsGenericType && contract.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                {
                    var element = contract.GenericTypeArguments[0];
                    var closed = typeof(SequenceFactory<>).MakeGenericType(element);
                    return (Factory)Activator.CreateInstance(closed)!;
                }
            }
            throw new Exception("Missing sequence contract");
        };
        Check(fromSequence(typeof(byte[])), new byte[] { 1, 2 }, typeof(byte), 2);
        Check(fromSequence(typeof(List<ushort>)), new List<ushort> { 2, 4, 6 }, typeof(ushort), 3);

        var cache = new ConcurrentDictionary<Type, Factory>();
        Factory first = Cached(cache, typeof(int[]));
        Factory second = Cached(cache, typeof(int[]));
        if (first != second) throw new Exception("Cache identity");
        Check(first, new[] { 4, 5, 6, 7 }, typeof(int), 4);

        Check(Forward(typeof(IEnumerable<short>)), new short[] { 11 }, typeof(short), 1);
        Check(Default(typeof(long)), new long[] { 8, 9 }, typeof(long), 2);

        // A user method with the framework spelling has no contract that
        // forwards the key. Its callback must not grow a fabricated factory.
        var other = new LocalCache<Type, Factory>();
        if (other.GetOrAdd(typeof(decimal[]), static t =>
            (Factory)Activator.CreateInstance(typeof(UnusedFactory<>).MakeGenericType(t.GetElementType()!))!) != null)
            throw new Exception("Unexpected callback.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Factory Cached(ConcurrentDictionary<Type, Factory> cache, Type key) =>
        cache.GetOrAdd(key, static type =>
        {
            var closed = typeof(ArrayFactory<>).MakeGenericType(type.GetElementType()!);
            return (Factory)Activator.CreateInstance(closed)!;
        });

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Factory Forward(Type type) => FromContract(type);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Factory FromContract(Type contract) =>
        (Factory)Activator.CreateInstance(typeof(ArrayFactory<>).MakeGenericType(contract.GenericTypeArguments[0]))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Factory Default(Type item) =>
        (Factory)Activator.CreateInstance(typeof(ArrayFactory<>).MakeGenericType(item))!;

    static void Check(Factory factory, object input, Type expected, int count)
    {
        if (factory.GetType().GetGenericArguments()[0] != expected || factory.Count(input) != count)
            throw new Exception("Wrong factory or generic argument");
        Console.WriteLine(expected.Name);
        Console.WriteLine(count);
    }
}

abstract class Factory
{
    public abstract int Count(object input);
}

sealed class ArrayFactory<[DynamicallyAccessedMembers(D.PublicConstructors | D.PublicFields)] T> : Factory
{
    public ArrayFactory() { }
    public ArrayFactory(int unused) => throw new Exception("Unexpected constructor");
    public override int Count(object input) => new Buffer<T>((T[])input).Count;
}

sealed class SequenceFactory<T> : Factory
{
    public override int Count(object input) => new Buffer<T>(new List<T>((IEnumerable<T>)input).ToArray()).Count;
}

sealed class Buffer<T>(T[] data)
{
    public int Count => data.Length;
}

sealed class LocalCache<TKey, TValue> where TValue : class
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public TValue? GetOrAdd(TKey key, Func<TKey, TValue> callback) => null;
}

sealed class UnusedFactory<T> : Factory
{
    public override int Count(object input) => throw new InvalidOperationException();
}
