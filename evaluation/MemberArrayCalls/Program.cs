using System.Reflection;
using System.Runtime.CompilerServices;

sealed class First;
sealed class Second;

sealed class Storage<T>
{
    public static int Value;
    public static void Set(int v) => Value = v;
    public static void Add(int v) => Value += v;
    public static string Show() => typeof(T).Name + "/" + Value;
    public static string Unused() => throw new InvalidOperationException();
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Read(MethodInfo[] readers) => (string)readers[1].Invoke(null, null)!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Write(MethodBase[] writers, int v)
    {
        foreach (MethodBase writer in writers)
            writer.Invoke(null, [v]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Apply(TypeInfo owner, int value)
    {
        Write([owner.GetDeclaredMethod("Set")!, owner.GetDeclaredMethod("Add")!], value);
        if ((int)owner.GetDeclaredField("Value")!.GetValue(null)! != 2 * value)
            throw new Exception("Field was not updated");
        return Read([owner.GetDeclaredMethod("Unused")!, owner.GetDeclaredMethod("Show")!]);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Run(Type arg, int value) => Apply(typeof(Storage<>).MakeGenericType(arg).GetTypeInfo(), value);

    static int Main()
    {
        if (Run(typeof(First), 7) != "First/14" || Run(typeof(Second), 9) != "Second/18")
            throw new Exception("Incorrect owner or array element");
        Console.WriteLine("Member array calls passed");
        return 100;
    }
}
