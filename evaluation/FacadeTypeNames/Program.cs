using System;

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
        return 100;
    }
}
