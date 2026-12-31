using System;
using System.Runtime.InteropServices;
using System.Threading;
using WindAOT.Windows;
using static WindAOT.Windows.WindowsRuntime;

internal static unsafe class Program
{
    [WinRTMethod("Windows.Foundation.IUriRuntimeClassFactory", "CreateUri")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_create_uri", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int CreateUri(nint factory, nint text, nint* uri);

    [WinRTMethod("Windows.Foundation.IUriRuntimeClass", "get_AbsoluteUri")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_absolute_uri", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetAbsoluteUri(nint uri, nint* text);

    [WinRTMethod("Windows.Foundation.IUriRuntimeClass", "get_Port")]
    [DllImport("__Internal", EntryPoint = "windaot_winrt_call_port", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int GetPort(nint uri, int* port);

    private static int WinRT()
    {
        const string payload = "Wind\0风\U0001F343";
        nint sample = CreateString(payload);
        try
        {
            if (ReadString(sample) != payload || ReadString(0) != "") return 20;
        }
        finally { DeleteString(sample); }

        const string address = "https://example.org:8443/path?q=2";
        nint input = CreateString(address);
        nint factory = 0, uri = 0, output = 0;
        try
        {
            factory = GetFactory("Windows.Foundation.Uri");
            Check(CreateUri(factory, input, &uri));
            if (uri == 0) return 21;
            int port;
            if (GetPort(0, &port) != unchecked((int)0x80004003)) return 22;
            if (GetPort(factory, &port) >= 0) return 23;
            Check(GetPort(uri, &port));
            if (port != 8443) return 24;
            Check(GetAbsoluteUri(uri, &output));
            if (ReadString(output) != address) return 25;
            Console.WriteLine("WinRT ABI OK");
            return 0;
        }
        finally
        {
            DeleteString(output);
            Release(uri);
            Release(factory);
            DeleteString(input);
        }
    }

    private static int Frame()
    {
        WindowsSurface.GetSize(out int width, out int height);
        if (width < 1 || height < 1) return 30;
        int pitch = checked(4 * width);
        var data = new byte[checked(pitch * height)];
        for (int y = 0; y < height; ++y)
        for (int x = 0; x < width; ++x)
        {
            int i = y * pitch + x * 4;
            data[i] = (byte)(255 * x / width);
            data[i + 1] = (byte)(255 * y / height);
            data[i + 2] = 48;
            data[i + 3] = 255;
        }
        WindowsSurface.Present(data, pitch);
        Console.WriteLine("Direct3D present OK");
        return 0;
    }

    private static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "WindAOT activation") Console.WriteLine("Launch arguments OK");
        else if (args.Length != 0) return 10;
        if (!OperatingSystem.IsWindows() || !BitConverter.IsLittleEndian) return 11;
        if (IntPtr.Size == 4) Console.WriteLine("32-bit");
        else if (IntPtr.Size == 8) Console.WriteLine("64-bit");
        else return 12;
        int state = 0;
        var thread = new Thread(() =>
        {
            try { throw new ArgumentException("thread"); }
            catch (ArgumentException ex) { if (ex.Message == "thread") Interlocked.Increment(ref state); }
        });
        thread.Start();
        thread.Join();
        GC.Collect();
        if (state != 1) return 13;
        int status = WinRT();
        if (status != 0) return status;
        status = Frame();
        if (status == 0) Console.WriteLine("PASS WindowsProbe");
        return status;
    }
}
