using System.Reflection;
using System.Runtime.CompilerServices;

static class Targets
{
    public static int ViaInvoke() => 17;
    public static int ViaDelegate() => 29;
    public static int Optional() => 31;
    public static int MetadataOnly() => throw new Exception("The metadata-only body was called");
}

class Worker<T>(T value)
{
    public T Read() => value;
    public T Unused() => throw new Exception("Unused method");
}

sealed class Counter
{
    public int Value;
    public Counter(int value) => Value = value;
    public Counter() => Value = 733;
}

sealed class Reflected
{
    public static int CalledThroughType() => 83;
    public static int Unused() => throw new Exception("Wrong generic lookup");
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Execute(MethodBase operation, object? owner) =>
        operation.Invoke(owner, null) ?? throw new Exception("Null result");

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object Forward(MethodInfo operation, object? owner, bool recurse) =>
        recurse ? Forward(operation, owner, false) : Execute(operation, owner);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Func<int> Bind(MethodInfo operation) => (Func<int>)operation.CreateDelegate(typeof(Func<int>));

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Describe(MethodInfo operation) => operation.Name;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static object? Initialize(MethodBase operation, Counter instance) => operation.Invoke(instance, null);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Closed<T>() => (int)Forward(typeof(T).GetMethod("CalledThroughType")!, null, true);

    static void Main(string[] args)
    {
        var a = typeof(Targets).GetMethod(nameof(Targets.ViaInvoke))!;
        var b = typeof(Targets).GetMethod(nameof(Targets.ViaDelegate))!;
        var c = typeof(Targets).GetMethod(nameof(Targets.Optional))!;
        var meta = typeof(Targets).GetMethod(nameof(Targets.MetadataOnly))!;
        Console.WriteLine(Describe(meta));
        Console.WriteLine((int)Forward(a, null, true));
        Console.WriteLine(Bind(b)());
        Console.WriteLine(Bind(args.Length == 0 ? c : b)());
        Console.WriteLine((string)Forward(typeof(Worker<string>).GetMethod("Read")!, new Worker<string>("ok"), true));
        Console.WriteLine((int)Forward(typeof(Worker<int>).GetMethod("Read")!, new Worker<int>(41), false));
        var counter = new Counter(104);
        Console.WriteLine(Initialize(typeof(Counter).GetConstructor(Type.EmptyTypes)!, counter) is null);
        Console.WriteLine(counter.Value);
        Console.WriteLine(Closed<Reflected>());
    }
}
