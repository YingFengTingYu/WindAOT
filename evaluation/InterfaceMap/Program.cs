using System.Reflection;
using System.Runtime.CompilerServices;

interface IStep
{
    int Move(int n);
    int Position { get; }
    static int Helper() => 9;
}

interface ITag { }
interface IDefault { int Get() => 5; }
interface IConvert<T> { T Convert(T value); }
interface IFactory { static abstract int Make(); }
interface IGeneric { T Echo<T>(T value); }
interface IProducer<out T> { T Produce(); }
interface IStaticGeneric { static abstract T Copy<T>(T value); }

sealed class Producer : IProducer<string>, IStaticGeneric
{
    public string Produce() => "produced";
    public static T Copy<T>(T value) => value;
}

class GenericBase : IGeneric
{
    public virtual T Echo<T>(T value) => value;
}

sealed class GenericChild : GenericBase
{
    public override T Echo<T>(T value) => value;
}

class Step : IStep
{
    public virtual int Move(int n) => n + 1;
    public int Position => 8;
    public int Move(string s) => s.Length;
}

sealed class Child : Step, ITag, IDefault
{
    public override int Move(int n) => n + 2;
}

sealed class Explicit : IStep
{
    int IStep.Move(int n) => n + 3;
    int IStep.Position => 3;
    public int Move(int n) => -1;
}

readonly struct Value : IConvert<int>
{
    public int Convert(int value) => value + 4;
}

sealed class ConvertBox<T> : IConvert<T>
{
    public T Convert(T value) => value;
}

sealed class Methods : IGeneric, IFactory
{
    public T Echo<T>(T value) => value;
    public static int Make() => 21;
}

sealed class NeverCreated : IDefault
{
    public int Get() => 11;
}

static class Program
{
    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static InterfaceMapping Read(Type target, Type contract) => target.GetInterfaceMap(contract);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static InterfaceMapping StepMap(Type target) => Read(target, typeof(IStep));

    static int Main()
    {
        var s = new Child();
        var a = typeof(Child).GetInterfaceMap(typeof(IStep));
        Check(a.TargetType == typeof(Child) && a.InterfaceType == typeof(IStep)
            && a.InterfaceMethods.Length == 2 && a.TargetMethods.Length == 2, "map structure");
        Check(a.InterfaceMethods.GetType() == typeof(MethodInfo[]) && a.TargetMethods.GetType() == typeof(MethodInfo[]),
            "typed arrays");
        Check(a.InterfaceMethods[0] == typeof(IStep).GetMethod(nameof(IStep.Move))
            && a.TargetMethods[0] == typeof(Child).GetMethod(nameof(Child.Move), new[] { typeof(int) }),
            "overloaded method with override");
        Check(a.InterfaceMethods[1].Name == "get_Position" && a.TargetMethods[1].DeclaringType == typeof(Step)
            && a.TargetMethods[1].ReflectedType == typeof(Child), "inherited getter");
        Check((int)a.TargetMethods[0].Invoke(s, new object[] { 2 })! == 4
            && (int)a.InterfaceMethods[0].Invoke(s, new object[] { 3 })! == 5, "invoke mapped methods");

        var e = new Explicit();
        var b = StepMap(typeof(Explicit));
        Check(b.TargetMethods[0].IsPrivate && b.TargetMethods[0].Name == "IStep.Move"
            && (int)b.TargetMethods[0].Invoke(e, new object[] { 4 })! == 7, "explicit implementation");
        var d = typeof(Child).GetInterfaceMap(typeof(IDefault));
        Check(d.TargetMethods[0] == d.InterfaceMethods[0] && d.TargetMethods[0].ReflectedType == typeof(IDefault)
            && (int)d.TargetMethods[0].Invoke(s, null)! == 5, "default interface method");
        var t = typeof(Child).GetInterfaceMap(typeof(ITag));
        Check(t.TargetMethods.Length == 0 && t.InterfaceMethods.Length == 0, "empty interface");
        var v = typeof(Value).GetInterfaceMap(typeof(IConvert<int>));
        Check((int)v.TargetMethods[0].Invoke(new Value(), new object[] { 8 })! == 12,
            "value type and closed interface");
        var g = typeof(ConvertBox<string>).GetInterfaceMap(typeof(IConvert<string>));
        Check(g.InterfaceMethods[0].DeclaringType == typeof(IConvert<string>)
            && g.TargetMethods[0].DeclaringType == typeof(ConvertBox<string>)
            && (string)g.TargetMethods[0].Invoke(new ConvertBox<string>(), new object[] { "ok" })! == "ok",
            "closed generic receiver");
        var gm = typeof(Methods).GetInterfaceMap(typeof(IGeneric));
        Check(gm.InterfaceMethods[0].IsGenericMethodDefinition && gm.TargetMethods[0].IsGenericMethodDefinition
            && gm.TargetMethods[0] == typeof(Methods).GetMethod(nameof(Methods.Echo)), "generic definition");
        var stm = typeof(Methods).GetInterfaceMap(typeof(IFactory));
        Check(stm.TargetMethods[0].IsStatic && stm.InterfaceMethods[0].IsStatic
            && (int)stm.TargetMethods[0].Invoke(null, null)! == 21, "static abstract implementation");
        var unused = typeof(NeverCreated).GetInterfaceMap(typeof(IDefault));
        Check(unused.TargetMethods[0].DeclaringType == typeof(NeverCreated), "unallocated target");
        a.TargetMethods[0] = null!;
        Check(Read(typeof(Child), typeof(IStep)).TargetMethods[0] != null, "independent snapshots");
        var covariant = typeof(Producer).GetInterfaceMap(typeof(IProducer<object>));
        Check(covariant.InterfaceMethods[0].DeclaringType == typeof(IProducer<object>)
            && covariant.TargetMethods[0].DeclaringType == typeof(Producer)
            && (string)covariant.TargetMethods[0].Invoke(new Producer(), null)! == "produced", "variant interface");
        var over = typeof(GenericChild).GetInterfaceMap(typeof(IGeneric));
        Check(over.TargetMethods[0].IsGenericMethodDefinition
            && over.TargetMethods[0].DeclaringType == typeof(GenericChild), "generic override");
        var copy = typeof(Producer).GetInterfaceMap(typeof(IStaticGeneric));
        Check(copy.TargetMethods[0].IsStatic && copy.TargetMethods[0].IsGenericMethodDefinition
            && copy.TargetMethods[0].DeclaringType == typeof(Producer), "static generic method");
        var array = typeof(int[]).GetInterfaceMap(typeof(System.Collections.IEnumerable));
        Check(array.InterfaceMethods.Length == 1 && array.TargetMethods[0].DeclaringType == typeof(Array)
            && array.TargetMethods[0].ReflectedType == typeof(int[]), "non-generic array interface");

        try { typeof(Child).GetInterfaceMap(null!); throw new Exception(); }
        catch (ArgumentNullException ex) { Check(ex.ParamName == "interfaceType", "null interface"); }
        try { typeof(IStep).GetInterfaceMap(typeof(IStep)); throw new Exception(); }
        catch (ArgumentException) { Check(true, "interface target"); }
        try { typeof(Child).GetInterfaceMap(typeof(Step)); throw new Exception(); }
        catch (ArgumentException) { Check(true, "class argument"); }
        try { typeof(Child).GetInterfaceMap(typeof(IConvert<int>)); throw new Exception(); }
        catch (ArgumentException) { Check(true, "unimplemented interface"); }
        try { typeof(int[]).GetInterfaceMap(typeof(IEnumerable<int>)); throw new Exception(); }
        catch (ArgumentException ex)
        {
            Check(ex.Message == "Interface maps for generic interfaces on arrays cannot be retrieved.",
                "generic array interface");
        }
        return 100;
    }
}
