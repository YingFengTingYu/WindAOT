using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Receiver
{
    public void Bound() { }
    public static void StaticBound() { }
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Direct() => 17;
    public static void Never() { }
}

sealed class Dormant { }
delegate int Operation(int x);
static class Data
{
    public static int Written;
#pragma warning disable CS0649
    public static Dormant? Unused;
#pragma warning restore CS0649
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type? Find(string name) => Type.GetType(name);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo? Signature(Type delegateType) => delegateType.GetMethod("Invoke");

    [MethodImpl(MethodImplOptions.NoInlining)]
    static int Count(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly).Length;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        bool usage = args.Length == 1 && args[0] == "usage";
        Action instance = new Receiver().Bound;
        Action shared = Receiver.StaticBound;
        Check(instance.Method.Name == "Bound" && shared.Method.Name == "StaticBound", "delegate identities");
        Check(Receiver.Direct() == 17, "direct call");
        Check(Count(typeof(Receiver)) == (usage ? 3 : 2), "method visibility");
        Data.Written = 73;
        var data = Find("Data");
        Check((data != null) == usage, "field owner");
        if (usage)
        {
            Check((int)data!.GetField("Written")!.GetValue(null)! == 73, "used field");
            Check(data.GetField("Unused") == null, "unused field");
        }
        Check(Find("Dormant") == null, "unused field type");
        Operation operation = x => x + 1;
        var invoke = Signature(operation.GetType());
        Check(invoke?.ReturnType == typeof(int) && invoke.GetParameters().Length == 1, "delegate signature");
        return 100;
    }
}
