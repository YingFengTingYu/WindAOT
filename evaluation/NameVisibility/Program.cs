using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;

sealed class TokenOnly { }
sealed class ByLiteral { }
public class Parent
{
    public sealed class Nested { }
}
class Base { }
sealed class Child : Base { }
sealed class Argument { }
sealed class Box<T> { }
static class Called
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static string Run() => "called";
}
sealed class ByDependency
{
    public static int Selected() => 22;
}

sealed class Dead { }
public sealed class PublicDead { }
static class Unreached { public static int Lost() => 21; }

static class Program
{
    [DynamicDependency(nameof(Unreached.Lost), typeof(Unreached))]
    static void Unused() { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Display(Type type) => type.Name;

    [UnconditionalSuppressMessage("Trimming", "IL2057", Justification = "Check which runtime names survive a closed-world build.")]
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Query(string name)
    {
        Type? type = Type.GetType(name, throwOnError: false);
        Console.WriteLine(name + " " + (type == null ? "missing" : type.Name));
    }

    [DynamicDependency(nameof(ByDependency.Selected), typeof(ByDependency))]
    static void Main(string[] args)
    {
        Console.WriteLine(Display(typeof(TokenOnly)));
        Console.WriteLine(Display(Type.GetType("ByLiteral", throwOnError: true)!));
        Console.WriteLine(Display(typeof(Parent.Nested)));
        Console.WriteLine(Display(typeof(Child)));
        Console.WriteLine(Display(typeof(Box<Argument>)));
        Console.WriteLine(Called.Run());
        foreach (string name in args)
            Query(name);
    }
}
