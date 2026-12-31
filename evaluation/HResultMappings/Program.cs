using System.Runtime.InteropServices;

internal static class Program
{
    private static int Main()
    {
        const int notImplemented = unchecked((int)0x80004001);
        const int invalidCast = unchecked((int)0x80004002);
        const int failure = unchecked((int)0x80004005);
        Check(Marshal.GetExceptionForHR(0) is null && Marshal.GetExceptionForHR(1) is null);
        var ex = Marshal.GetExceptionForHR(notImplemented);
        Check(ex?.GetType() == typeof(NotImplementedException) && ex.HResult == notImplemented);
        Check(ex is SystemException && !string.IsNullOrEmpty(ex.Message));
        Check(new NotImplementedException().HResult == notImplemented);
        Check(Marshal.GetExceptionForHR(invalidCast) is InvalidCastException);
        Check(Marshal.GetExceptionForHR(failure) is COMException { HResult: failure });
        try { Marshal.ThrowExceptionForHR(notImplemented); return 1; }
        catch (NotImplementedException error) { Check(error.HResult == notImplemented); }
        return 100;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new Exception("Incorrect HRESULT conversion");
        Console.WriteLine("PASS");
    }
}
