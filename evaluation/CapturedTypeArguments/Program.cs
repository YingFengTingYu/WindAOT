using System.Reflection;
using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;
sealed class Third;

static class Pair<T, U>
{
    public static string Read() => typeof(T).Name + "/" + typeof(U).Name;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Read(Type left, Type right)
    {
        Type type = typeof(Pair<,>).MakeGenericType(left, right);
        return (string)type.GetMethod("Read")!.Invoke(null, null)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Task<string> Start(Type left, Type right) => Task.Run(() => Read(left, right));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<string> Bind(Type left, Type right) => () =>
    {
        Type type = typeof(Pair<,>).MakeGenericType(right, left);
        return (string)type.GetTypeInfo().GetDeclaredMethod("Read")!.Invoke(null, null)!;
    };

    static int Main()
    {
        var a = Start(typeof(First), typeof(Second));
        var b = Start(typeof(Second), typeof(Third));
        var c = Bind(typeof(First), typeof(Third));
        Task.WaitAll(a, b);
        GC.Collect();
        if (a.Result != "First/Second" || b.Result != "Second/Third" || c() != "Third/First")
            throw new Exception("Incorrect captured argument binding");
        Console.WriteLine("Captured type arguments passed");
        return 100;
    }
}
