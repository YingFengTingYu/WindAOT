using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

sealed class ImplementationAttribute(Type type) : Attribute
{
    public Type Type { get; } = type;
}

[Implementation(typeof(Measure<long>))]
interface IMeasure
{
    int Size();
}

[DynamicInterfaceCastableImplementation]
interface Measure<T> : IMeasure
{
    int IMeasure.Size() => Unsafe.SizeOf<T>();
}

class Proxy : IDynamicInterfaceCastable
{
    public bool IsInterfaceImplemented(RuntimeTypeHandle type, bool throwIfNotImplemented)
        => Type.GetTypeFromHandle(type)!.IsDefined(typeof(ImplementationAttribute));

    public RuntimeTypeHandle GetInterfaceImplementation(RuntimeTypeHandle type)
        => Type.GetTypeFromHandle(type)!.GetCustomAttribute<ImplementationAttribute>()!.Type.TypeHandle;
}

readonly struct Cell<T>(T item)
{
    public T Value { get; } = item;
}

class Operations<T>
{
    public static T Copy(T value) => value;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Argument() => typeof(Cell<Cell<object>>);

    static int Main()
    {
        GC.KeepAlive(new Operations<Cell<Cell<string>>>());
        var closed = typeof(Operations<>).MakeGenericType(Argument());
        var copy = closed.GetMethod(nameof(Operations<int>.Copy))!
            .CreateDelegate<Func<Cell<Cell<object>>, Cell<Cell<object>>>>();
        object marker = new object();
        if (!ReferenceEquals(copy(new(new(marker))).Value.Value, marker))
            throw new Exception("Nested shared argument");

        object instance = new Proxy();
        if (((IMeasure)instance).Size() != sizeof(long))
            throw new Exception("Attribute-selected dynamic implementation");
        Console.WriteLine("PASS canonical arguments and dynamic interface handles");
        return 100;
    }
}
