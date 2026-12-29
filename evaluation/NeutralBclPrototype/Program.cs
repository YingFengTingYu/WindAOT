using System;
using System.Runtime.InteropServices;
using NeutralBcl;

internal static class Program
{
    // This binding belongs to the Linux target adapter, NOT NeutralBcl.Core.
    [DllImport("libc", EntryPoint = "getpid")]
    private static extern int GetLinuxProcessId();

    private static int Main()
    {
        Console.WriteLine($"width={TargetFacts.PointerSize}");
        Console.WriteLine($"storage={TargetFacts.StorageWidth()}");
        Console.WriteLine($"little={TargetFacts.LittleEndian}");
        Console.WriteLine($"os={TargetFacts.Os}");
        Console.WriteLine($"recordSize={TargetFacts.RecordSize()}");
        Console.WriteLine($"valueOffset={TargetFacts.RecordValueOffset()}");
        Console.WriteLine($"overflow={TargetFacts.CheckedWordConversionRejects(long.MaxValue)}");
        Console.WriteLine($"pid={TargetFacts.IsProcessIdValid(GetLinuxProcessId)}");
        return 0;
    }
}
