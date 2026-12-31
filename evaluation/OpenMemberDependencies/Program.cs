using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Store<T>
{
    public static int Read(int offset) => offset;
    public static int Read(string name) => name.Length;
    public static int Size() => 5;
    public static int Unused() => 0;
    public static int Count;
    public static int UnusedField;
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Inspect(Type owner)
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.DeclaredOnly;
        var methods = owner.GetMethods(flags);
        if (methods.Length != 2) throw new Exception("method count " + methods.Length);
        bool read = false, size = false;
        foreach (var method in methods)
        {
            if (method.Name == "Read" && method.GetParameters()[0].ParameterType == typeof(int)) read = true;
            if (method.Name == "Size") size = true;
        }
        var fields = owner.GetFields(flags);
        if (!read || !size || fields.Length != 1 || fields[0].Name != "Count")
            throw new Exception("independent selections");
    }

    [DynamicDependency("Read(System.Int32)", typeof(Store<>))]
    [DynamicDependency(nameof(Store<int>.Count), typeof(Store<>))]
    static int Main()
    {
        if (typeof(Store<>).GetMethod(nameof(Store<int>.Size)) == null) return 1;
        Inspect(typeof(Store<>));
        Console.WriteLine("PASS independent open generic member roots");
        return 100;
    }
}
