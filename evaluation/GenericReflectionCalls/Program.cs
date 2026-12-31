using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Left;
sealed class Right;

sealed class Pair<T>
{
    public string Describe<U>() where U : class => typeof(T).Name + "/" + typeof(U).Name;
}

static class Program
{
    static int checks;

    static void Check(bool value)
    {
        if (!value) throw new Exception("Failed generic call check " + (checks + 1));
        ++checks;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Describe(Type owner, Type first, Type second)
    {
        var type = owner.MakeGenericType(first);
        var obj = Activator.CreateInstance(type);
        var method = type.GetTypeInfo().GetDeclaredMethod("Describe")!.MakeGenericMethod(second);
        Check(method.DeclaringType == type);
        return (string)method.Invoke(obj, null)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo Find() => typeof(Program).GetMethod(nameof(Capture))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo FindPrivate() => typeof(Program).GetMethod(nameof(Identity),
        BindingFlags.NonPublic | BindingFlags.Static)!;

    public static Type Capture<T>() => typeof(T);
    static Type Identity<T>() => typeof(T);

    static int Main()
    {
        Check(Describe(typeof(Pair<>), typeof(Left), typeof(Right)) == "Left/Right");
        Check(Describe(typeof(Pair<>), typeof(Right), typeof(Left)) == "Right/Left");
        try { Describe(typeof(Pair<>), typeof(Left), typeof(int)); Check(false); }
        catch (ArgumentException) { Check(true); }
        var method = Find().MakeGenericMethod(typeof(Left));
        Check((Type)method.Invoke(null, null)! == typeof(Left));
        Check((Type)FindPrivate().MakeGenericMethod(typeof(Right)).Invoke(null, null)! == typeof(Right));
        Console.WriteLine("Generic reflection calls passed " + checks);
        return 100;
    }
}
