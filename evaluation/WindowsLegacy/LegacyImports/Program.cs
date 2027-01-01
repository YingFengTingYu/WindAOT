using System.Runtime.InteropServices;

static unsafe class Program
{
    // These have the same name and ABI as CoreLib's import. Only CoreLib
    // may be rebound to the desktop time zone adapter.
    [DllImport("WindAOT.NoSuchClock.dll", EntryPoint = "GetDynamicTimeZoneInformation", ExactSpelling = true)]
    static extern uint Missing(void* zone);

    [DllImport("kernel32.dll", EntryPoint = "GetDynamicTimeZoneInformation", ExactSpelling = true)]
    static extern uint Query(void* zone);

    static void Main()
    {
        if (string.IsNullOrEmpty(TimeZoneInfo.Local.StandardName))
            throw new InvalidOperationException("BCL time zone");
        Console.WriteLine("Local time zone resolved");
        byte* data = stackalloc byte[512];
        try
        {
            Missing(data);
            throw new InvalidOperationException("Unexpected desktop redirection");
        }
        catch (DllNotFoundException) { Console.WriteLine("App-owned module stays independent"); }

        nint kernel = NativeLibrary.Load("kernel32.dll");
        bool available;
        try { available = NativeLibrary.TryGetExport(kernel, "GetDynamicTimeZoneInformation", out _); }
        finally { NativeLibrary.Free(kernel); }
        try
        {
            if (Query(data) == uint.MaxValue || !available)
                throw new InvalidOperationException("Unexpected app-owned import result");
            Console.WriteLine("App called the Windows API");
        }
        catch (EntryPointNotFoundException) when (!available)
        {
            Console.WriteLine("App observed the absent Windows API");
        }
    }
}
