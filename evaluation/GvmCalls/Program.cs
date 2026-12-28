using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;

interface ISource
{
    Type Read<T>();
    T Echo<T>(T value);
}

class Source : ISource
{
    public virtual Type Read<T>() => typeof(T);
    public virtual T Echo<T>(T value) => value;
}

sealed class Arrays : Source
{
    public override Type Read<T>() => typeof(T[]);
}

static class Reader<T>
{
    // Constant MethodSpecs need no runtime context, even when T varies.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type FixedInterface(ISource source) => source.Read<string>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type FixedClass(Source source) => source.Read<int>();

    // One ABI, separate closed dispatchers in the class dictionaries.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type ByInterface(ISource source) => source.Read<T>();

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type ByClass(Source source) => source.Read<T>();

    // The concrete function pointer types differ for First and Second.
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static T Echo(ISource source, T value) => source.Echo<T>(value);
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type ByMethod<T>(ISource source) => source.Read<T>();

    static void Check(Source instance, Type fixedInterface, Type fixedClass, Type first, Type second)
    {
        ISource source = instance;
        if (Reader<First>.FixedInterface(source) != fixedInterface || Reader<Second>.FixedInterface(source) != fixedInterface
            || Reader<First>.FixedClass(instance) != fixedClass || Reader<Second>.FixedClass(instance) != fixedClass
            || Reader<First>.ByInterface(source) != first || Reader<Second>.ByInterface(source) != second
            || Reader<First>.ByClass(instance) != first || Reader<Second>.ByClass(instance) != second
            || ByMethod<First>(source) != first || ByMethod<Second>(source) != second)
            throw new Exception("Wrong class, method or receiver selected by a shared call.");

        var a = new First();
        var b = new Second();
        if (Reader<First>.Echo(source, a) != a || Reader<Second>.Echo(source, b) != b)
            throw new Exception("Wrong concrete argument ABI.");
        Func<Type> left = source.Read<First>;
        Func<Type> right = source.Read<Second>;
        GC.Collect();
        if (left() != first || right() != second || left == right || left.Method == right.Method
            || left.Method.DeclaringType != instance.GetType() || left.Method.GetGenericArguments()[0] != typeof(First)
            || right.Method.GetGenericArguments()[0] != typeof(Second)
            || !ReferenceEquals(right.Method.Invoke(instance, null), second))
            throw new Exception("Sharing changed a closed method identity.");
    }

    static void Main()
    {
        Check(new Source(), typeof(string), typeof(int), typeof(First), typeof(Second));
        Check(new Arrays(), typeof(string[]), typeof(int[]), typeof(First[]), typeof(Second[]));
        try
        {
            _ = Reader<First>.ByInterface(null!);
            throw new Exception("Missing callvirt null check.");
        }
        catch (NullReferenceException) { }
        Console.WriteLine("closed generic virtual calls passed");
    }
}
