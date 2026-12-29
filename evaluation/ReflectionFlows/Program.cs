using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    [DynamicDependency(nameof(Independent.Read), typeof(Independent))]
    [DynamicDependency("Read()", typeof(Jagged[][]))]
    [DynamicDependency("Inspect()", typeof(Cell<int>))]
    static void Main(string[] args)
    {
        bool first = args.Length == 0;
        Console.WriteLine(Cycle(typeof(Recursive), 2));
        Console.WriteLine(Select(typeof(Left), typeof(Right), first));
        Console.WriteLine(Select(typeof(Left), typeof(Right), !first));
        Console.WriteLine(Generic<string>());
        Console.WriteLine(Generic<object>());
        Console.WriteLine(Generic<string>());
        Console.WriteLine(Mixed(typeof(Known), args.Length > 1));
        Console.WriteLine(Replaced(typeof(Overwritten)));
        Console.WriteLine((int)ThroughReturn(typeof(Returned)).GetMethod("Read")!.Invoke(null, null)!);
        Store(typeof(Stored));
        Console.WriteLine((int)saved!.GetMethod("Read")!.Invoke(null, null)!);
        Console.WriteLine(((Constructed)Make(typeof(Constructed))).Count);
        Console.WriteLine(Interfaces(typeof(Tagged)));
        Console.WriteLine(Guard<int>(typeof(Live)));
        Console.WriteLine(Guard<string>(typeof(Dead)));

        if (args.Length > 1)
        {
            Console.WriteLine(ByRef(typeof(Escaped)));
            Console.WriteLine(Virtual(new Derived(), typeof(VirtualOnly)));
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Read([DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)] Type type)
        => (int)type.GetMethod("Read")!.Invoke(null, null)!;

    static int Forward(Type type) => Read(type);
    static int Cycle(Type type, int depth) => depth == 0 ? Forward(type) : Back(type, depth);
    static int Back(Type type, int depth) => Cycle(type, depth - 1);
    static int Select(Type left, Type right, bool first) => Forward(first ? left : right);
    static int Generic<T>() => Forward(typeof(Cell<T>));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Unresolved() => typeof(Opaque);

    static int Mixed(Type value, bool unknown) => Forward(unknown ? Unresolved() : value);
    static int Replaced(Type value)
    {
        value = typeof(Replacement);
        return Forward(value);
    }

    [return: DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
    static Type ThroughReturn(Type value) => value;

    [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicMethods)]
    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods, typeof(Grid[,]))]
    static Type? saved;
    static void Store(Type value) => saved = value;

    static object Make(Type value) => Activator.CreateInstance(value)!;
    static int Interfaces(Type value) => value.GetInterfaces().Length;
    static int Guard<T>(Type value) => typeof(T) == typeof(int) ? Forward(value) : 0;

    [DynamicDependency(nameof(Dead.Read), typeof(Dead))]
    static void NotCalled() { }

    static int ByRef(Type value)
    {
        Change(ref value);
        return Forward(value);
    }

    static void Change(ref Type value) => value = Unresolved();
    static int Virtual(Base receiver, Type value) => receiver.Execute(value);
}

abstract class Base { public abstract int Execute(Type type); }
sealed class Derived : Base { public override int Execute(Type type) => Program.Read(type); }

static class Cell<T>
{
    static int count;
    public static int Read() => ++count;
    // The dependency names Cell<int>, which never occurs in executable IL.
    // Its method applies to the Cell<string> and Cell<object> owners above.
    private static int Inspect() => count;
}

sealed class Constructed
{
    internal int Count;
    public Constructed() { Count = 37; }
    public Constructed(int unused) { Count = -1; }
}

interface ITag { }
sealed class Tagged : ITag { }
static class Recursive { public static int Read() => 11; private static int Unused() => -1; }
static class Left { public static int Read() => 13; }
static class Right { public static int Read() => 17; }
static class Known { public static int Read() => 19; }
static class Replacement { public static int Read() => 23; }
static class Returned { public static int Read() => 29; }
static class Stored { public static int Read() => 31; }
static class Live { public static int Read() => 41; }
static class Independent { public static int Read() => 43; }
static class Overwritten { public static int Read() => -1; }
static class Dead { public static int Read() => -2; }
static class Escaped { public static int Read() => -3; }
static class Opaque { public static int Read() => -4; }
static class VirtualOnly { public static int Read() => -5; }
sealed class Jagged
{
    public static int Read() => 47;
    public static int Read(int unused) => -6;
}
sealed class Grid
{
    public static int Read() => 53;
    private static int Unused() => -7;
}
