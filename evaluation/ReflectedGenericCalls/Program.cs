using System.Reflection;
using System.Runtime.CompilerServices;

interface ICode
{
    static abstract int Read();
    static virtual int Offset() => 1;

    public static int Invoke<T>() where T : ICode
    {
        Func<int> read = T.Read;
        Func<int> offset = T.Offset;
        return read() + offset();
    }
}

sealed class First : ICode
{
    public static int Read() => 10;
}

sealed class Second : ICode
{
    static int ICode.Read() => 20;
    public static int Offset() => 2;
}

sealed class Third : ICode
{
    public static int Read() => 30;
}

sealed class Container<T> : ICode
{
    public static int Read() => typeof(T) == typeof(string) ? 40 : -1;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Select() => typeof(Second);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Wrap<T>() => typeof(Container<T>);

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        static Type Local() => typeof(First);

        var definition = typeof(ICode).GetMethod(nameof(ICode.Invoke))!;
        var first = definition.MakeGenericMethod(Local());
        Check(first.GetGenericMethodDefinition() == definition && first.GetGenericArguments()[0] == typeof(First),
            "local function and definition");
        Check((int)first.Invoke(null, null)! == 11, "local and default static virtual");
        var second = definition.MakeGenericMethod(Select());
        Check((int)second.Invoke(null, null)! == 22, "explicit implementation and override");
        Check(second != first && second.GetGenericMethodDefinition() == first.GetGenericMethodDefinition(),
            "distinct closed methods");
        Check((int)definition.MakeGenericMethod(Types<Third>.Get()).Invoke(null, null)! == 31,
            "generic owner in another assembly");
        Check((int)definition.MakeGenericMethod(Wrap<string>()).Invoke(null, null)! == 41, "constructed return");
        try
        {
            definition.MakeGenericMethod(typeof(int));
            throw new Exception("invalid constraint accepted");
        }
        catch (ArgumentException) { Console.WriteLine("PASS constraint rejection"); }
        Check(second.MetadataToken == first.MetadataToken, "shared definition token");
        return 100;
    }
}
