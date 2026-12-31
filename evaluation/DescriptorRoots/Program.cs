using System.Reflection;
using System.Runtime.CompilerServices;

class Catalog
{
    public static int Embedded() => 3;
    public static int External(int value) => value + 1;
    public static int External(string value) => 55;
    public static void Optional() { }
    public static void Unlisted() { }
    public int Number = 9;
    public int Index { get; set; }
    public event EventHandler Changed { add { } remove { } }
    class Kept { }
    class UnlistedType { }
}

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static MemberInfo[] Members(Type type) => type.GetMembers();

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type? Nested(Type type, string name) =>
        type.GetNestedType(name, BindingFlags.NonPublic | BindingFlags.Public);

    [MethodImpl(MethodImplOptions.NoInlining)]
    static Type? Resolve(string name) => Type.GetType(name);

    static void Check(bool success, string name)
    {
        if (!success) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main(string[] args)
    {
        var members = Members(typeof(Catalog));
        int Count(string name)
        {
            int count = 0;
            foreach (var m in members)
                if (m.Name == name) count++;
            return count;
        }

        Check(Count("Embedded") == 1 && Count("Number") == 1, "embedded members");
        Check(Count("Index") == 1 && Count("Changed") == 1, "property and event");
        Check(Count("External") == 1, "external overload");
        Check(Count("Optional") == (args.Length == 0 ? 1 : 0), "feature switch");
        Check(Count("Unlisted") == 0, "unlisted method");
        Check(Nested(typeof(Catalog), "Kept") != null, "nested type");
        Check(Nested(typeof(Catalog), "UnlistedType") == null, "unlisted nested type");
        Check(Resolve("Library.Widget, Facade")?.Assembly.GetName().Name == "Target", "forwarder");
        return 100;
    }
}
