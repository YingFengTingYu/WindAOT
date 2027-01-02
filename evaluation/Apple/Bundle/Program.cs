using System.Runtime.InteropServices;

// A plain portable application that imports its native bundle reader without
// referencing AppKit, UIKit, or an Apple .NET workload from managed code.
static class Program
{
    [DllImport("__Internal")] static extern nint ReadBundlePath();
    [DllImport("__Internal")] static extern void ReleaseBundlePath(nint path);

    static int Main(string[] args)
    {
        Console.WriteLine($"Apple bundle {RuntimeInformation.RuntimeIdentifier} [{string.Join(", ", args)}]");
        if (OperatingSystem.IsMacOS() == OperatingSystem.IsIOS()) return 1;
        if (!args.Contains("two words") || !args.Contains("雪")) return 2;
        nint path = ReadBundlePath();
        if (path == 0) return 3;
        try
        {
            string file = Marshal.PtrToStringUTF8(path)!;
            if (File.ReadAllText(file).Trim() != "Apple 构建资源") return 4;
        }
        finally { ReleaseBundlePath(path); }
        // Exercise the managed writer factory, including its internal OutputEncoding call.
        if (OperatingSystem.IsIOS() && Console.Out.Encoding.CodePage != 65001) return 5;
        Console.Out.Flush();
        Console.Error.WriteLine("Apple stderr");
        Console.WriteLine("PASS Apple bundle");
        return 0;
    }
}
