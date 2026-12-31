using System.Reflection;
using System.Runtime.CompilerServices;

sealed class Alpha { }
sealed class Beta { }
sealed class Cell<T>
{
    public Type Read() => typeof(T);
}
static class Helpers
{
    public static Type First<T, U>() => typeof(T);
}

static class Store
{
    private static readonly Dictionary<string, Type> Primary = new();
    private static Dictionary<string, Type> Secondary = new();

    static Store()
    {
        Primary.Add("open", typeof(Cell<>));
        Primary["item"] = typeof(Alpha);
        Secondary["item"] = typeof(Beta);
        Register();
    }

    static void Register()
    {
        Primary["entry"] = typeof(Helpers);
        Secondary["nested"] = typeof(Alpha[,][]);
    }

    public static Type Definition => Primary["open"];
    public static Type HelpersType => Primary["entry"];
    public static Type Left => Primary["item"];
    public static Type Right => Secondary["item"];
    public static Type Grid => Secondary["nested"];
    public static void Replace(Type t) => Secondary["item"] = t;
}

static class Program
{
    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
        Console.WriteLine("PASS " + label);
    }

    static int Main()
    {
        Type first = Store.Definition.MakeGenericType(Store.Left);
        var instance = Activator.CreateInstance(first);
        Check((Type)first.GetMethod("Read")!.Invoke(instance, null)! == typeof(Alpha), "added definition");
        Type second = Store.Definition.MakeGenericType(Store.Right);
        Check((Type)second.GetMethod("Read")!.Invoke(Activator.CreateInstance(second), null)! == typeof(Beta),
            "same key in a different dictionary");
        MethodInfo method = Store.HelpersType.GetMethod("First")!;
        Check((Type)method.MakeGenericMethod(Store.Grid, Store.Right).Invoke(null, null)! == typeof(Alpha[,][]),
            "helper registration and mixed array type");
        Store.Replace(typeof(Alpha));
        Check(Store.Right == typeof(Alpha), "mutable dictionary is read at runtime");
        Check(Store.Definition.MakeGenericType(Store.Right) == first, "changed value selects a retained instantiation");
        return 100;
    }
}
