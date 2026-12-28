using System.Runtime.CompilerServices;

// Leave AppContext.SetData unreferenced so trimming must preserve the startup writer.
static class Program
{
    private const string Invariant = "System.Globalization.Invariant";
    private const string Predefined = "System.Globalization.PredefinedCulturesOnly";

    [ModuleInitializer]
    internal static void Capture()
    {
        Check(Invariant);
        Check(Predefined);
    }

    private static void Check(string name)
    {
        object? before = AppContext.GetData(name);
        bool present = AppContext.TryGetSwitch(name, out bool enabled);
        string value = before switch
        {
            null => "<absent>",
            string text => text,
            _ => throw new InvalidOperationException("Expected a string property")
        };
        Console.WriteLine(name + "=" + value);
        if (present != (before != null) || enabled != (before != null && bool.Parse(value)))
            throw new InvalidOperationException("Switch does not match its backing property");
        AppContext.SetSwitch(name, !enabled);
        if (!AppContext.TryGetSwitch(name, out bool changed) || changed == enabled ||
            AppContext.GetData(name) != before)
            throw new InvalidOperationException("SetSwitch should only override switch reads");
    }

    private static void Main()
    {
        GC.Collect();
        Console.WriteLine(AppContext.GetData(Invariant) as string ?? "<absent>");
        Console.WriteLine(AppContext.GetData(Predefined) as string ?? "<absent>");
    }
}
