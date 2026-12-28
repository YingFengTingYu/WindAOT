using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("libc", EntryPoint = "getpid")]
    private static extern int GetPid();

    private static int Main()
    {
        // The logical libc name must work for both import and explicit load.
        if (GetPid() != Environment.ProcessId) return 1;
        var handle = NativeLibrary.Load("libc");
        try
        {
            if (!NativeLibrary.TryGetExport(handle, "getpid", out var pid) || pid == 0) return 2;
            if (NativeLibrary.TryGetExport(handle, "WindAOT_Missing_Libc_Export", out _)) return 3;
            if (NativeLibrary.TryLoad("./libc", out var relative))
            {
                NativeLibrary.Free(relative);
                return 4;
            }
        }
        finally
        {
            NativeLibrary.Free(handle);
        }
        Console.WriteLine("libc imports and explicit paths passed");
        return 0;
    }
}
