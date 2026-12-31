using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicMethods)]
interface IContract
{
    private static int Helper() => 0;
}

sealed class Actual : IContract
{
    private int Kept() => 1;
    public int Unused() => 2;
}

sealed class Unallocated : IContract
{
    private void Hidden() { }
}

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicMethods)]
class Unqueried
{
    private int Hidden() => 3;
}

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicMethods)]
class BareReceiver
{
    private int Hidden() => 4;
}

[DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicMethods)]
sealed class ExactReceiver
{
    private int Hidden() => 5;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type RuntimeType(IContract value)
    {
        var type = value.GetType();
        if (type.BaseType != typeof(object)) throw new Exception("runtime base");
        return type;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type BareType(BareReceiver value) => value.GetType();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type ExactType(ExactReceiver value)
    {
        var type = value.GetType();
        if (type.BaseType != typeof(object)) throw new Exception("sealed base");
        return type;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static MethodInfo[] Listed(Type type) => type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
        | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly);

    static int Main()
    {
        var instance = new Actual();
        var methods = Listed(RuntimeType(instance));
        foreach (var method in methods) Console.WriteLine(method.Name);
        if (methods.Length != 1 || methods[0].Name != "Kept" || (int)methods[0].Invoke(instance, null) != 1)
            throw new Exception("runtime type contract, count " + methods.Length);
        if (Listed(typeof(IContract)).Length != 0) throw new Exception("interface members");
        if (Listed(typeof(Unallocated)).Length != 0) throw new Exception("type token");
        GC.KeepAlive(new Unqueried());
        if (Listed(typeof(Unqueried)).Length != 0) throw new Exception("allocation alone");
        if (Listed(BareType(new BareReceiver())).Length != 0) throw new Exception("bare GetType helper");
        if (Listed(ExactType(new ExactReceiver())).Length != 0) throw new Exception("sealed static receiver");
        Console.WriteLine("PASS GetType receiver and allocation");
        return 100;
    }
}
