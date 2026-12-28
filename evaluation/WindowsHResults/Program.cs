using System.Runtime.InteropServices;

static class Program
{
    const string WinRT = "api-ms-win-core-winrt-string-l1-1-0.dll";

    [DllImport(WinRT, ExactSpelling = true, PreserveSig = false)]
    static extern nint WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string? text, int length);

    [DllImport(WinRT, ExactSpelling = true)]
    static extern nint WindowsGetStringRawBuffer(nint text, out uint length);

    [DllImport(WinRT, ExactSpelling = true, PreserveSig = false)]
    static extern void WindowsDeleteString(nint text);

    [DllImport("ole32.dll", EntryPoint = "CLSIDFromString", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int RawGuid(string text, out Guid id);

    [DllImport("ole32.dll", EntryPoint = "CLSIDFromString", ExactSpelling = true,
        CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern void ReadGuid(string text, out Guid id);

    [DllImport("ole32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern string StringFromCLSID(in Guid id);

    [DllImport("ole32.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    static extern void CoUninitialize();

    static void Check(bool ok)
    {
        if (!ok) throw new Exception("HRESULT mismatch");
    }

    static void CheckNegative(Action action, int expected)
    {
        try { action(); }
        catch (Exception e)
        {
            Check(e.HResult == expected && Marshal.GetHRForException(e) == expected);
            Console.WriteLine(e.GetType().Name);
            return;
        }
        throw new Exception("negative HRESULT accepted");
    }

    [MTAThread]
    static void Main()
    {
        Check(Marshal.GetHRForException(null) == 0);
        const string guid = "{ABCDEF01-4567-4A93-93AB-FFBCA7654321}";
        Check(RawGuid(guid, out Guid id) == 0);
        Check(StringFromCLSID(in id) == guid);
        ReadGuid(guid, out var explicitResult);
        Check(explicitResult == id);
        int failure = RawGuid("{", out _);
        Check(failure < 0);
        CheckNegative(() => ReadGuid("{", out _), failure);
        Console.WriteLine("String return and explicit output passed");

        // A second initialization on the same thread can return S_FALSE.
        CoInitializeEx(0, 0);
        try
        {
            CoInitializeEx(0, 0);
            CoUninitialize();
        }
        finally { CoUninitialize(); }
        Console.WriteLine("Positive status passed");

        if (!NativeLibrary.TryLoad(WinRT, out var module)) return;
        NativeLibrary.Free(module);
        const string sample = "desktop 世界";
        var h = WindowsCreateString(sample, sample.Length);
        try
        {
            var data = WindowsGetStringRawBuffer(h, out uint length);
            Check(length == sample.Length && Marshal.PtrToStringUni(data, (int)length) == sample);
        }
        finally { WindowsDeleteString(h); }
        CheckNegative(() => { _ = WindowsCreateString(null, 1); }, unchecked((int)0x80004003));
        Console.WriteLine("WinRT handle passed");
    }
}
