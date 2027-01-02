using System.Runtime.CompilerServices;
static class Program
{
    [ModuleInitializer]
    internal static void BeforeMain()
    {
        Console.OutputEncoding = new System.Text.UTF8Encoding(false);
        Check("WindAOT.Test.中文??/\"字", "值??/\"\\末");
        Check("WindAOT.Test.Array", "[true,47,\"value\"]");
        Check("WindAOT.Test.Nested", "{\"a\":true,\"n\":47}");
        Check("WindAOT.Test.Null", "null");
        Check("WindAOT.Test.Empty", "");
        if (!AppContext.TryGetSwitch("WindAOT.Test.Switch", out bool enabled) || !enabled) throw new Exception("switch before main");
        Console.WriteLine("ModuleInitializer=PASS");
    }
    private static void Check(string name, string expected)
    {
        if (AppContext.GetData(name) is not string text || text != expected)
            throw new Exception(name + ": " + AppContext.GetData(name));
        Console.WriteLine(name + "=" + text);
    }
    private static void Main() => Console.WriteLine("Main=PASS");
}
