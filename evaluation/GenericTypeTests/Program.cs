using System.Reflection;
using System.Runtime.CompilerServices;

internal static class Program
{
    private class NoExact<T>;
    private class NoCast<T>;
    private class OnlyExact<T>;
    private class OnlyCast<T>;
    private class ExactArm;
    private class CastArm;
    private class Late<T>;
    private class Parent<T>;
    private sealed class Child : Parent<string>;
    private class Template<T>;
    private class TemplateArm;
    private class GenericBase<T>;
    private class Derived<T> : GenericBase<T>;
    private class Uninitialized<T>;
    private class Token<T>;
    private static int calls;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Input(object arg)
    {
        calls++;
        return arg;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Consume(object arg) { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Probe(object arg)
    {
        if (Input(arg).GetType() == typeof(NoExact<object>)) Consume(new ExactArm());
        if (Input(arg) is NoCast<object>) Consume(new CastArm());
        if (Input(arg).GetType() == typeof(Template<object>)) Consume(new TemplateArm());
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Exact(object arg) => arg.GetType() == typeof(OnlyExact<string>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Cast(object arg) => arg is OnlyCast<string>;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Available(object arg)
    {
        if (arg.GetType() == typeof(Late<string>)) return 1;
        if (arg is Parent<string>) return 2;
        if (arg is GenericBase<string>) return 3;
        if (arg.GetType() == typeof(Uninitialized<int>)) return 4;
        return 0;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Metadata(Type type) => type == typeof(Token<string>);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Delayed(bool child) => child ? new Child() : new Late<string>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type Argument() => typeof(string);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object Activate() =>
        Activator.CreateInstance(typeof(Template<>).MakeGenericType(Argument()))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static object ActivateChild() =>
        Activator.CreateInstance(typeof(Derived<>).MakeGenericType(Argument()))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Type? Lookup(Type owner, string name) =>
        owner.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static bool Usable(Type? type)
    {
        if (type == null) return false;
        try
        {
            RuntimeHelpers.GetUninitializedObject(type);
            return true;
        }
        catch (NotSupportedException) { return false; }
    }

    private static int Main()
    {
        var obj = new object();
        Probe(obj);
        if (calls != 3 || Exact(obj) || Cast(obj) || Cast(null!)) return 1;
        try
        {
            Probe(null!);
            return 2;
        }
        catch (NullReferenceException) { }
        if (calls != 4 || Available(obj) != 0) return 3;
        if (Available(Delayed(false)) != 1 || Available(Delayed(true)) != 2) return 4;
        Probe(Activate());
        if (calls != 7 || Lookup(typeof(Program), nameof(TemplateArm)) == null) return 5;
        if (Available(ActivateChild()) != 3) return 10;
        if (Available(RuntimeHelpers.GetUninitializedObject(typeof(Uninitialized<int>))) != 4) return 11;
        if (!Metadata(typeof(Token<string>)) || Metadata(typeof(object))) return 12;
        if (Usable(Lookup(typeof(Program), nameof(ExactArm)))) return 6;
        if (Usable(Lookup(typeof(Program), nameof(CastArm)))) return 7;
        if (Lookup(typeof(Program), "OnlyExact`1") != null) return 8;
        if (Lookup(typeof(Program), "OnlyCast`1") != null) return 9;
        Console.WriteLine("Generic type tests passed");
        return 100;
    }
}
