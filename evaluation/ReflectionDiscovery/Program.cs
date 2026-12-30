using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;

static class Program
{
    sealed class Trimmed
    {
        public int Field;
        public int Property => Field;
        [MethodImpl(MethodImplOptions.NoInlining)]
        public int Run() => Property + 1;
    }

    sealed class Kept
    {
        public int Field = 5;
        public int Property => Field;
        public int Run() => 17;
        public int Run(int n) => n * 2;
    }

    const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type Unknown(object value) => value.GetType();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Query(Type type, bool strict)
    {
        try
        {
            var method = type.GetMethod("Run", Declared);
            Check(!strict && method == null, "absent method");
        }
        catch (PlatformNotSupportedException error) when (strict)
        {
            Check(error.Message.Contains("reflection trimming"), "strict diagnostic");
            return;
        }
        Check(type.GetMethods(Declared).Length == 0, "empty method enumeration");
        Check(type.GetField("Field", Declared) == null && type.GetFields(Declared).Length == 0, "field lookup");
        Check(type.GetProperty("Property", Declared) == null && type.GetProperties(Declared).Length == 0, "property lookup");
        Check(type.GetMember("Run", Declared).Length == 0, "member lookup");
        try { type.GetMethod(null!); throw new Exception("missing argument check"); }
        catch (ArgumentNullException) { Console.WriteLine("PASS null argument"); }
    }

    [DynamicDependency(DynamicallyAccessedMemberTypes.PublicMethods | DynamicallyAccessedMemberTypes.PublicFields
        | DynamicallyAccessedMemberTypes.PublicProperties, typeof(Kept))]
    static int Main(string[] args)
    {
        var hidden = new Trimmed { Field = 41 };
        Check(hidden.Run() == 42, "direct execution");
        Query(Unknown(hidden), args.Length != 0);
        var instance = new Kept();
        var type = typeof(Kept);
        Check((int)type.GetMethod("Run", Type.EmptyTypes)!.Invoke(instance, null)! == 17, "known method");
        Check((int)type.GetMethod("Run", new[] { typeof(int) })!.Invoke(instance, new object[] { 9 })! == 18, "overload");
        Check((int)type.GetField("Field")!.GetValue(instance)! == 5 && (int)type.GetProperty("Property")!.GetValue(instance)! == 5,
            "known field and property");
        try { type.GetMethod("Run"); throw new Exception("missing ambiguity"); }
        catch (AmbiguousMatchException) { Console.WriteLine("PASS ambiguous match"); }
        return 100;
    }
}
