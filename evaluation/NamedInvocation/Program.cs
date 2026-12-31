using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Marker { }

class Group<T>
{
    public int Measure(params T[] items)
        => items != null && items.GetType() == typeof(T[]) ? items.Length : -1;
}

static class Program
{
    const BindingFlags Call = BindingFlags.Public | BindingFlags.InvokeMethod | BindingFlags.Static;
    const BindingFlags Search = BindingFlags.NonPublic | BindingFlags.Static;
    static Type typeArgument = typeof(Marker);
    static Group<Marker> instance = new();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo? Lookup(Type type, string name) => type.GetMethod(name, Search);

    static int Hidden() => 23;

    public static int Sum(int start, params int[] values)
    {
        foreach (int i in values) start += i;
        return start;
    }

    public static int Pick(int value) => value;
    public static int Pick(params int[] values) => -1;
    public static int Optional(int value = 17) => value;

    static void Check(object? value, int expected)
    {
        if ((int)value! != expected)
            throw new Exception("Unexpected binding " + value);
    }

    static int Main()
    {
        typeof(Program).GetMethod(nameof(Hidden), Search);
        Check(Lookup(typeof(Program), nameof(Hidden))!.Invoke(null, null), 23);

        Check(instance.Measure(null!), -1);
        var closed = typeof(Group<>).MakeGenericType(typeArgument);
        Check(closed.InvokeMember(nameof(Group<Marker>.Measure), BindingFlags.Public | BindingFlags.Instance
            | BindingFlags.InvokeMethod, null, instance, new object[] { new Marker() }), 1);
        Check(typeof(Program).InvokeMember(nameof(Sum), Call, null, null, [1]), 1);
        Check(typeof(Program).InvokeMember(nameof(Sum), Call, null, null, [1, 2, 3]), 6);
        Check(typeof(Program).InvokeMember(nameof(Sum), Call, null, null, [1, new[] { 4, 8 }]), 13);
        Check(typeof(Program).InvokeMember(nameof(Pick), Call, null, null, [9]), 9);
        Check(typeof(Program).InvokeMember(nameof(Optional), Call | BindingFlags.OptionalParamBinding,
            null, null, []), 17);
        try
        {
            typeof(Program).InvokeMember(nameof(Sum), Call, null, null, [3, "wrong"]);
            throw new Exception("Incompatible elements");
        }
        catch (MissingMethodException) { }

        Console.WriteLine("PASS named invocation and parameter arrays");
        return 100;
    }
}
