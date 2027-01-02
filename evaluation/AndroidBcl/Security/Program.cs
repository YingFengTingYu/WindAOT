internal static partial class Program
{
    private static int checks;

    private static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
        Console.WriteLine("PASS " + name);
        checks++;
    }

    internal static int Main(string[] args)
    {
        try
        {
            Run(args);
            if (checks == 0) throw new InvalidOperationException("No checks ran.");
            Console.WriteLine($"PASS {checks} checks");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAIL after {checks} checks: {error}");
            return 1;
        }
    }
}
