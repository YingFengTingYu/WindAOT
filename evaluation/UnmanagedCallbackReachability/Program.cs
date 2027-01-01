using System.Runtime.InteropServices;
using System.Diagnostics.Tracing;
internal static unsafe class Program
{
    private static void Main()
    {
        delegate* unmanaged<int,int> callback = &Used;
        int actual = callback(21);
        if (actual != 42) throw new Exception("callback mismatch");
        Console.WriteLine("Used=42");
    }
    [UnmanagedCallersOnly]
    private static int Used(int x) => x * 2;
    [UnmanagedCallersOnly]
    private static int Unused() => EventSource.GetSources().Count();
    [UnmanagedCallersOnly(EntryPoint = "wind_test_named_export")]
    public static int Exported() => 19;
}
