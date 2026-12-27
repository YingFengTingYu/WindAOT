using System.Reflection;
using System.ComponentModel;
using CatalogLibrary;
using Forward = BindingSignatures.Pair<BindingSignatures.Cell<int>, BindingSignatures.Cell<string>>;
using Reverse = BindingSignatures.Pair<BindingSignatures.Cell<string>, BindingSignatures.Cell<int>>;

namespace BindingSignatures;

public sealed class Cell<T> { }
public sealed class Pair<T, U> { }

public static class Samples
{
    public static void Take(Forward[] value) { }
    public static void Take(ref Forward[] value) { }
    public static void Take(ref Forward[,] value) { }
    public static void Take(ref Forward[][] value) { }
    public static void Take(ref Reverse[] value) { }
    public static void Repeat(ref Forward[] value) { }
}

public static class Store<T>
{
    public static ref T[] Echo(ref T[] value) => ref value;
}

public static unsafe class Callbacks
{
    public static void First(delegate*<int, short, long> value) { }
    public static void Second(delegate*<short, int, long> value) { }
    public static void Again(delegate*<int, short, long> value) { }
}

internal static class Program
{
    private static string Product(Assembly source) =>
        source.GetCustomAttribute<AssemblyProductAttribute>()!.Product;

    private static void CheckAttributes()
    {
        if (Catalog.Version != "3.7.19" || Catalog.Title != "Runtime catalog" || Catalog.Build != "3.7-rc")
            throw new Exception("Library metadata lost during static initialization");
        var source = typeof(Catalog).Assembly;
        if (Product(source) != "Sample library")
            throw new Exception("An assembly passed to a helper lost its product");
        int keys = 0;
        foreach (var row in source.GetCustomAttributes<AssemblyMetadataAttribute>())
            keys |= (row.Key, row.Value) switch { ("first", "north") => 1, ("second", "south") => 2, _ => 0 };
        if (keys != 3) throw new Exception("Multiple assembly attributes");
        var method = typeof(Catalog).GetMethod("Run")!;
        if (method.GetCustomAttribute<DescriptionAttribute>()?.Description != "action"
            || method.GetCustomAttribute<ObsoleteAttribute>() != null)
            throw new Exception("Wrong method attributes");
        Console.WriteLine(Catalog.Title + " " + Catalog.Version + " " + Catalog.Build);
    }

    private static Type Parameter(MethodInfo method)
    {
        var parameter = method.GetParameters()[0];
        if (parameter.Member != method)
            throw new Exception("Parameter lost its declaring method");
        return parameter.ParameterType;
    }

    private static void Check(MethodInfo? method, Type expected)
    {
        if (method is null || Parameter(method) != expected)
            throw new Exception("Wrong overload or parameter type");
    }

    private static void Main()
    {
        CheckAttributes();
        SharedFields.Verify();
        StaticStorage.Verify();
        ReadonlyArgumentCases.Verify();
        SlotWidths.Verify();
        MethodTableCases.Verify();
        FieldOffsetCases.Verify();
        var byRef = typeof(Forward[]).MakeByRefType();
        var reverse = typeof(Reverse[]).MakeByRefType();
        var matrix = typeof(Forward[,]).MakeByRefType();
        var jagged = typeof(Forward[][]).MakeByRefType();
        Check(typeof(Samples).GetMethod("Take", [typeof(Forward[])]), typeof(Forward[]));
        Check(typeof(Samples).GetMethod("Take", [byRef]), byRef);
        Check(typeof(Samples).GetMethod("Take", [reverse]), reverse);
        Check(typeof(Samples).GetMethod("Take", [matrix]), matrix);
        Check(typeof(Samples).GetMethod("Take", [jagged]), jagged);
        Check(typeof(Samples).GetMethod("Repeat"), byRef);
        if (typeof(Samples).GetMethod("Take", [typeof(Reverse[,]).MakeByRefType()]) != null)
            throw new Exception("Unexpected overload");

        var a = typeof(Store<Forward>).GetMethod("Echo")!;
        var b = typeof(Store<Reverse>).GetMethod("Echo")!;
        Check(a, byRef);
        Check(b, reverse);
        if (a.ReturnType != byRef || b.ReturnType != reverse)
            throw new Exception("Wrong generic return type");

        var first = Parameter(typeof(Callbacks).GetMethod("First")!);
        var second = Parameter(typeof(Callbacks).GetMethod("Second")!);
        var again = Parameter(typeof(Callbacks).GetMethod("Again")!);
        var args = first.GetFunctionPointerParameterTypes();
        if (first != again || first == second || first.GetFunctionPointerReturnType() != typeof(long)
            || args.Length != 2 || args[0] != typeof(int) || args[1] != typeof(short)
            || second.GetFunctionPointerParameterTypes()[0] != typeof(short))
            throw new Exception("Wrong function pointer signature");
        Console.WriteLine("Binding signatures OK");
    }
}
