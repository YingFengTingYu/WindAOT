using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private delegate int First();
    private delegate int Second();

    private static class Targets
    {
        public static int One() => 1;
        public static int Two() => 2;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static MethodInfo Read(Delegate value) => value.Method;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Lookup(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);

    public static int Main()
    {
        First first = Targets.One;
        Second second = Targets.Two;
        if (first() + second() != 3) return 1;
        var target = Lookup(typeof(Program), nameof(Targets));
        if (target == null) return 2;
        if (target.GetMethod(nameof(Targets.One)) != Read(first)) return 3;
        // Read has an erased parameter. ILC keeps other delegate targets too.
        if (target.GetMethod(nameof(Targets.Two)) == null) return 4;
        Console.WriteLine("Unknown delegate receiver passed");
        return 100;
    }
}
