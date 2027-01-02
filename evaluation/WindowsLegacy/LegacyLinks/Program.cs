using System.Runtime.InteropServices;

// Exercise the real BCL call without requesting elevation or changing policy.
string source = Path.GetTempFileName();
string link = source + ".lnk-test";
try
{
    nint kernel = NativeLibrary.Load("kernel32.dll");
    bool supported;
    try { supported = NativeLibrary.TryGetExport(kernel, "CreateSymbolicLinkW", out _); }
    finally { NativeLibrary.Free(kernel); }
    File.WriteAllText(source, "marker");
    try
    {
        File.CreateSymbolicLink(link, source);
        if (!supported || File.ReadAllText(link) != "marker")
            throw new InvalidOperationException("Invalid link");
        Console.WriteLine("Symbolic link resolved");
    }
    catch (PlatformNotSupportedException) when (!supported)
    {
        Console.WriteLine("Symbolic links unsupported on this system");
        return 77;
    }
    catch (Exception ex) when (supported && (ex.HResult & 0xffff) == 1314)
    {
        Console.WriteLine("Symbolic link privilege not held");
    }
    return 0;
}
finally
{
    File.Delete(link);
    File.Delete(source);
}
