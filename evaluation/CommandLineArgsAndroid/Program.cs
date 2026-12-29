using System.Runtime.CompilerServices;

// Run with no arguments or with an empty string, "two words" and "中文🚀".
// Build a second time with -p:Parameterless=true to test startup without Main(args).
internal static class Program
{
    private static int s_earlyCount = -1;

    [ModuleInitializer]
    internal static void BeforeMain()
    {
        string[] first = Environment.GetCommandLineArgs();
        s_earlyCount = first.Length;
        Check(first);
        Array.Clear(first);
    }

    private static void Check(string[] values)
    {
        if (values.GetType() != typeof(string[]) || values.Length != s_earlyCount)
            throw new InvalidOperationException("command line shape");
        if (values.Length == 0) return; // A native host can explicitly supply argc == 0.
        if (string.IsNullOrEmpty(values[0]))
            throw new InvalidOperationException("program name");
        if (values.Length != 1 && (values.Length != 4 || values[1] != ""
            || values[2] != "two words" || values[3] != "中文🚀"))
            throw new InvalidOperationException("arguments");
    }

#if PARAMETERLESS
    private static void Main()
#else
    private static void Main(string[] args)
#endif
    {
        GC.Collect();
        string[] saved = Environment.GetCommandLineArgs();
        Check(saved);
#if !PARAMETERLESS
        if (args.Length != Math.Max(0, saved.Length - 1) || args.GetType() != typeof(string[])
            || ReferenceEquals(args, saved))
            throw new InvalidOperationException("Main array");
        for (int i = 0; i < args.Length; i++)
            if (args[i] != saved[i + 1])
                throw new InvalidOperationException("Main value");
        Array.Clear(args);
        Check(saved);
#endif
        string[] next = Environment.GetCommandLineArgs();
        if (ReferenceEquals(next, saved)) throw new InvalidOperationException("shared array");
        Array.Clear(saved);
        GC.Collect();
        Check(next);
        Check(Environment.GetCommandLineArgs());
        Console.WriteLine("arguments=" + s_earlyCount);
    }
}
