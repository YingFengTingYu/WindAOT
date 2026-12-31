using System.Reflection;
using System.Runtime.CompilerServices;

class Parent
{
    public int Inherited() => 7;
}

sealed class Store<T> : Parent
{
    public T Value;
    public Store(T value) => Value = value;
    public T Read() => Value;
    private int Private() => 9;
}

static class Calls
{
    public static T RequireValue<T>(T value) where T : struct => value;
    public static T Echo<T>(T value) => value;
    public static string Describe<T>() => typeof(T).FullName!;
    public static string Pick(string value) => "string " + value;
    public static string Pick(int value) => "number " + value;
}

static class Program
{
    public sealed class Nested { }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static string Opaque(string input) => new string(input.ToCharArray());

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        var store = Type.GetType(Opaque("Store`1[System.Int32]"), true)!;
        var instance = Activator.CreateInstance(store, new object[] { 42 });
        Check((int)store.GetMethod(Opaque("Read"))!.Invoke(instance, null)! == 42, "closed type");
        store.GetField(Opaque("Value"))!.SetValue(instance, 8);
        Check((int)store.GetMethod(Opaque("Read"))!.Invoke(instance, null)! == 8, "field");
        Check((int)store.GetMethod(Opaque("Private"), BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(instance, null)! == 9, "private method");
        Check((int)store.GetMethod(Opaque("Inherited"))!.Invoke(instance, null)! == 7, "base type");
        var calls = Assembly.GetExecutingAssembly().GetType(Opaque("Calls"), true)!;
        // A directive can name a MethodDef even when its argument cannot be
        // used by MakeGenericMethod. No callable body may escape that constraint.
        var required = calls.GetMethod(Opaque("RequireValue"))!;
        Check(required.IsGenericMethodDefinition, "constraint declaration");
        foreach (Type invalid in new[] { typeof(object), typeof(string), typeof(int?) })
        {
            try { required.MakeGenericMethod(invalid); throw new Exception("invalid method accepted"); }
            catch (ArgumentException) { Console.WriteLine("PASS invalid argument " + invalid.Name); }
        }
        var echo = calls.GetMethod(Opaque("Echo"))!.MakeGenericMethod(typeof(int));
        Check((int)echo.Invoke(null, new object[] { 91 })! == 91, "closed method");
        var nested = Type.GetType(Opaque("Program+Nested[]"), true)!;
        var describe = calls.GetMethod(Opaque("Describe"))!.MakeGenericMethod(nested);
        Check((string)describe.Invoke(null, null)! == "Program+Nested[]", "array of nested type");
        var pick = calls.GetMethod(Opaque("Pick"), new[] { typeof(string) });
        Check((string)pick!.Invoke(null, new object[] { "x" })! == "string x", "overload");
        return 100;
    }
}
