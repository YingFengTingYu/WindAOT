internal static partial class Program
{
    private static void Require(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private static int Main(string[] args)
    {
        try
        {
            Require(args.Length == 0 || (args.Length == 1 && args[0] == "large" && (Case == "Mapping" || Case == "Files")),
                "expected no arguments, or large for Mapping and Files");
            bool large = args.Length != 0;
            string platform = OperatingSystem.IsAndroid() ? "android" : "host";
            string run = $"{Case} {platform} {IntPtr.Size * 8} {(large ? "large" : "small")}";
            Console.WriteLine($"AndroidStorage START {run}");
            // The APK host enters the app's writable files directory. Test TMPDIR independently.
            string root = OperatingSystem.IsAndroid() ? "." : Path.GetTempPath();
            string name = "wa-存储-\U0001F331-" + Guid.NewGuid().ToString("N");
            Run(Path.Combine(root, name), large ? (1L << 32) + 65536 : 65536);
            Console.WriteLine($"AndroidStorage PASS {run}");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"AndroidStorage FAIL {Case} {error.GetType().Name}: {error.Message}");
            return 1;
        }
    }
}
