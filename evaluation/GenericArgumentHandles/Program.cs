using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private class CastOnly;
    private class EqualOnly;
    private class Named;
    private class CastAgain;
    private class EqualAgain;
    private class AlsoNamed;
    private class Receiver;
    private class Child : Receiver;
    private class Mixed;
    private class Later;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Test<T, U, V>(object obj, string name)
    {
        if (typeof(V).Name != name) return -1;
        int flags = 0;
        if (obj is T) flags |= 1;
        if (obj.GetType() == typeof(U)) flags |= 2;
        return flags;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Cast<T>(object obj) => obj is T;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Compare<T>(object obj) => obj.GetType() == typeof(T);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Both<T>(object obj, string name) =>
        obj is T || obj.GetType() == typeof(T) || typeof(T).Name == name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Lookup(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Create() => new Later();

    private static int Main()
    {
        object arg = new object();
        if (Test<CastOnly, EqualOnly, Named>(arg, nameof(Named)) != 0) return 1;
        if (Test<Receiver, Child, AlsoNamed>(new Child(), nameof(AlsoNamed)) != 3) return 2;
        if (Cast<CastAgain>(arg) || Compare<EqualAgain>(arg)) return 3;
        if (!Cast<Receiver>(new Child()) || Compare<Receiver>(new Child())) return 4;
        if (Cast<Later>(arg) || !Compare<Later>(Create())) return 5;
        if (!Both<Mixed>(arg, nameof(Mixed)) || !Both<Named>(arg, nameof(Named))) return 6;
        if (Lookup(typeof(Program), nameof(Named)) == null
            || Lookup(typeof(Program), nameof(AlsoNamed)) == null
            || Lookup(typeof(Program), nameof(Mixed)) == null) return 7;
        if (Lookup(typeof(Program), nameof(CastOnly)) != null) return 8;
        if (Lookup(typeof(Program), nameof(EqualOnly)) != null) return 9;
        if (Lookup(typeof(Program), nameof(CastAgain)) != null) return 10;
        if (Lookup(typeof(Program), nameof(EqualAgain)) != null) return 11;
        Console.WriteLine("Generic argument handles passed");
        return 100;
    }
}
