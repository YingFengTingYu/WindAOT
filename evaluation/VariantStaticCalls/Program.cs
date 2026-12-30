using System.Runtime.CompilerServices;

class Base;
class Mid : Base;
sealed class Leaf : Mid;

interface IInput<in T>
{
    static abstract string Accept(T value);
}
sealed class Both : IInput<Base>, IInput<Mid>
{
    public static string Accept(Base value) => "base";
    public static string Accept(Mid value) => "mid";
}
class Parent : IInput<Mid>
{
    public static string Accept(Mid value) => "parent";
}
sealed class Child : Parent, IInput<Base>
{
    public static string Accept(Base value) => "child";
}
sealed class Shadow : Parent
{
    public static new string Accept(Mid value) => "shadow";
}
sealed class Other<T> : Parent, IInput<T>
{
    static string IInput<T>.Accept(T value) => "explicit";
}

interface IResult<out T>
{
    static abstract T Get();
    static abstract T Convert<U>(U source);
}
sealed class Results : IResult<Leaf>
{
    public static Leaf Get() => new();
    static Leaf IResult<Leaf>.Convert<U>(U source) => new();
}

interface IFallback<in T>
{
    static virtual string Tag(T value) => typeof(T).Name;
}
sealed class DefaultOnly : IFallback<Base>
{
    public static string Tag(Leaf value) => "unrelated";
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Input<T, U>(U value, string expected) where T : IInput<U>
    {
        if (T.Accept(value) != expected) throw new Exception("direct " + expected);
        Func<U, string> call = T.Accept;
        if (call(value) != expected) throw new Exception("delegate " + expected);
        Console.WriteLine("PASS input " + expected);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Output<T, U>() where T : IResult<U>
    {
        Func<U> get = T.Get;
        if (get() is not Leaf || T.Get() is not Leaf) throw new Exception("covariant return");
        Func<int, U> convert = T.Convert<int>;
        if (T.Convert("x") is not Leaf || convert(1) is not Leaf) throw new Exception("generic method");
        Console.WriteLine("PASS output");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Fallback<T, U>(U value) where T : IFallback<U>
    {
        Func<U, string> call = T.Tag;
        if (call(value) != "Base" || T.Tag(value) != "Base")
            throw new Exception("default " + call(value) + " " + T.Tag(value));
        Console.WriteLine("PASS default");
    }

    static int Main()
    {
        Input<Both, Base>(new Base(), "base");
        Input<Both, Mid>(new Mid(), "mid");
        Input<Both, Leaf>(new Leaf(), "base");
        Input<Child, Base>(new Base(), "child");
        Input<Child, Mid>(new Mid(), "child");
        Input<Child, Leaf>(new Leaf(), "child");
        Input<Shadow, Mid>(new Mid(), "parent");
        Input<Other<Base>, Mid>(new Mid(), "explicit");
        Input<Other<Mid>, Mid>(new Mid(), "explicit");
        Input<Other<Leaf>, Mid>(new Mid(), "parent");
        Output<Results, Leaf>();
        Output<Results, Base>();
        Fallback<DefaultOnly, Leaf>(new Leaf());
        return 100;
    }
}
