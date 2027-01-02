using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static class Program
{
    [DllImport("ole32.dll")]
    private static extern int CoGetApartmentType(out int type, out int qualifier);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern void CoUninitialize();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateWindowExW(uint extended, string className, string title, uint style,
        int x, int y, int width, int height, nint parent, nint menu, nint instance, nint parameter);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint SendMessageTimeoutW(nint window, uint message, nuint wParam, nint lParam,
        uint flags, uint timeout, out nuint result);

    [DllImport("user32.dll")]
    private static extern int DestroyWindow(nint window);

    private static bool initializedInSta;

    [ModuleInitializer]
    internal static void Initialize() => initializedInSta = IsSta();

    private static bool IsSta()
    {
        if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return false;
        if (OperatingSystem.IsWindowsVersionAtLeast(6, 1))
            return CoGetApartmentType(out int kind, out _) == 0 && kind is 0 or 3;

        // CoGetApartmentType was introduced in Windows 7. On XP/Vista only
        // S_FALSE proves the STA was already initialized before this probe.
        int hr = CoInitializeEx(0, 2 /* COINIT_APARTMENTTHREADED */);
        if (hr >= 0) CoUninitialize();
        return hr == 1;
    }

    // A synchronous message to our own message-only window can finish only
    // while the receiving thread pumps. Bound both waits to diagnose a stall.
    private static void CheckPump(nint window, bool multiple)
    {
        using var first = new ManualResetEvent(false);
        using var ready = new AutoResetEvent(false);
        bool dispatched = false;
        var worker = new Thread(() =>
        {
            Thread.Sleep(40);
            const uint GetTextLength = 0x000e;
            const uint Block = 1;
            dispatched = SendMessageTimeoutW(window, GetTextLength, 0, 0, Block, 2500, out nuint length) != 0
                && length == 5;
            ready.Set();
        });
        worker.Start();
        bool signaled = multiple ? WaitHandle.WaitAny([first, ready], 5000) == 1 : ready.WaitOne(5000);
        if (!worker.Join(5000) || !signaled || !dispatched || ready.WaitOne(0))
            throw new Exception("STA event wait failed to dispatch a sent message or reset the event.");
    }

    [STAThread]
    private static void Main()
    {
        if (!initializedInSta || !IsSta())
            throw new Exception("The entry thread must be in the STA before module initialization.");
        using var a = new ManualResetEvent(true);
        using var b = new ManualResetEvent(true);
        if (!WaitHandle.WaitAll([a], 0) || WaitHandle.WaitAny([a, b], 0) != 0)
            throw new Exception("Wrong signaled handle.");
        try
        {
            _ = WaitHandle.WaitAll([a, b], 0);
            throw new Exception("STA accepted a multiple-object WaitAll.");
        }
        catch (NotSupportedException) { }
        var many = new WaitHandle[64];
        for (int i = 0; i < many.Length; i++) many[i] = a;
        try
        {
            _ = WaitHandle.WaitAny(many, 0);
            throw new Exception("STA accepted 64 handles.");
        }
        catch (NotSupportedException) { }
        nint window = CreateWindowExW(0, "STATIC", "entry", 0, 0, 0, 0, 0, -3, 0, 0, 0);
        if (window == 0) throw new Exception("Cannot create the local message window.");
        try
        {
            CheckPump(window, false);
            CheckPump(window, true);
        }
        finally { DestroyWindow(window); }
        Console.WriteLine("STA entry and reentrant waits passed");
    }
}
