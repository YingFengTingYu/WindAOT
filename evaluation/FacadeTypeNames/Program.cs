using System;
using System.Reflection;

static class Program
{
    static void Check(bool condition, string name)
    {
        if (!condition) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        Check(Type.GetType("System.Guid, mscorlib", true) == typeof(Guid), "mscorlib");
        Check(Type.GetType("System.DateTime, netstandard", true) == typeof(DateTime), "netstandard");
        Check(Type.GetType("System.DateOnly, System.Runtime", true) == typeof(DateOnly), "System.Runtime");
        Check(Type.GetType("System.DateOnly, mscorlib") == null, "retained type outside facade");
        Check(Type.GetType("System.Guid, Unknown.Assembly") == null, "unknown assembly");
        var facade = Assembly.Load("mscorlib, PublicKeyToken=cccccccccccccccc");
        Check(facade.GetName().Name == "mscorlib" && facade != typeof(Guid).Assembly,
            "forwarding assembly identity");
        Check(facade.GetType("System.Guid") == typeof(Guid), "forwarded lookup");
        Check(facade.GetType("System.DateOnly") == null, "forwarding boundary");
        Console.WriteLine(facade.FullName);
        return 100;
    }
}
