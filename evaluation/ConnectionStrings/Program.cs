using System.Data.Common;
using System.Diagnostics.Tracing;
using System.Reflection;

static class Program
{
    static void Main()
    {
        var builder = new DbConnectionStringBuilder { ConnectionString = "Server=local;Title=\"one;two\";Pooling=False" };
        if (builder.Count != 3 || (string)builder["title"] != "one;two")
            throw new Exception("initial parse");
        builder["Server"] = "remote";
        builder.Remove("pooling");
        var other = new DbConnectionStringBuilder { ConnectionString = builder.ConnectionString };
        if (!builder.EquivalentTo(other) || other.Count != 2) throw new Exception("round trip");
        try { builder.ConnectionString = "missing separator"; throw new Exception("invalid input"); }
        catch (ArgumentException) { }
        if (!builder.EquivalentTo(other)) throw new Exception("changed after error");
        Console.WriteLine("Connection strings passed");

        var provider = typeof(DbConnectionStringBuilder).Assembly.GetType("System.Data.DataCommonEventSource")!;
        var field = provider.GetField("Log", BindingFlags.Static | BindingFlags.NonPublic)!;
        var log = (EventSource)field.GetValue(null)!;
        if (log == null || !ReferenceEquals(log, field.GetValue(null)) || log.GetType() != provider
            || log.Name != "System.Data.DataCommonEventSource") throw new Exception("missing tracing identity");
        Console.WriteLine("Provider identity passed");
    }
}
