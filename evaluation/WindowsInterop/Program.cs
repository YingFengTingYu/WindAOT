using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Dn2Cpp.Evaluation;

internal static unsafe class Program
{
    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct PathInfo
    {
        [FieldOffset(0)] public long Source;
        [FieldOffset(20)] public long Target;
        [FieldOffset(68)] public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Monitor
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string? Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct InlineMonitor
    {
        public int Size;
        public Rect Bounds, Work;
        public uint Flags;
        public fixed char Device[32];
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate nint Proc(nint window, uint msg, nuint w, nint l);

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Scale(int value, int numerator, int denominator);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WindowClass
    {
        public uint Size, Style;
        public Proc Callback;
        public int ClassExtra, WindowExtra;
        public nint Instance, Icon, Cursor, Background;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Menu;
        [MarshalAs(UnmanagedType.LPWStr)] public string Name;
        public nint SmallIcon;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, nint attrs,
        uint mode, uint flags, nint template);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileSizeEx(SafeFileHandle handle, out long size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetHandleInformation(nint handle, out uint flags);
    [DllImport("kernel32.dll", SetLastError = true, ExactSpelling = true)]
    private static extern bool CreatePipe(out nint read, out nint write, nint attributes, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetHandleInformation", SetLastError = true, ExactSpelling = true)]
    private static extern bool PipeInfo(SafePipeHandle pipe, out uint flags);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint CreateEventW(nint security, bool manual, bool initial, nint name);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint ms);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll")]
    private static extern bool SetEvent(nint handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern nint GetModuleHandle(string? module);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint MonitorFromWindow(nint window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool GetMonitorInfo(nint handle, ref Monitor info);
    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetMonitorInfoW(nint handle, ref InlineMonitor info);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern ushort RegisterClassExW(ref WindowClass value);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool UnregisterClassW(string name, nint instance);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern nint CallWindowProcW(nint proc, nint window, uint msg, nuint w, nint l);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern nint GetProcAddress(nint module, string name);
    [DllImport("msvcrt.dll", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    private static extern int abs(int value);

    private static nint Procedure(nint window, uint msg, nuint w, nint l) =>
        msg == 0x8000 ? (nint)w + l : 0;

    private static void CheckCalls(Proc callback)
    {
        nint proc = Marshal.GetFunctionPointerForDelegate<Proc>(callback);
        nint address = GetProcAddress(GetModuleHandle("kernel32.dll"), "MulDiv");
        var scale = Marshal.GetDelegateForFunctionPointer<Scale>(address);
        for (int i = 0; i < 128; i++)
        {
            if (CallWindowProcW(proc, 0, 0x8000, (nuint)i, 3) != i + 3 ||
                scale(i, 12, 3) != 4 * i || abs(-i) != i)
                throw new InvalidOperationException("Native calling convention check failed.");
        }
    }

    private static void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        var path = new PathInfo { Source = -1, Target = 0x1122334455667788, Flags = 3 };
        Console.WriteLine(sizeof(PathInfo));
        Console.WriteLine((int)((byte*)&path.Target - (byte*)&path));
        Console.WriteLine(*(byte*)&path.Target == 0x88 && path.Target == 0x1122334455667788);
        using var missing = CreateFileW("missing-win64-probe-file.bin", 0, 7, 0, 3, 0, 0);
        int code = Marshal.GetLastWin32Error();
        Console.WriteLine(missing.IsInvalid && code == 2);
        using var file = CreateFileW("evaluation/WindowsInterop/Program.cs", 0, 7, 0, 3, 0, 0);
        var raw = file.DangerousGetHandle();
        Console.WriteLine(!file.IsInvalid && GetFileSizeEx(file, out long bytes) && bytes > 0);
        bool borrowed = false;
        file.DangerousAddRef(ref borrowed);
        file.Dispose();
        Console.WriteLine(borrowed && GetHandleInformation(raw, out _));
        file.DangerousRelease();
        Console.WriteLine(!GetHandleInformation(raw, out _) && file.IsClosed);
        try { _ = GetFileSizeEx(file, out _); }
        catch (ObjectDisposedException) { Console.WriteLine("closed"); }
        nint evt = CreateEventW(0, true, true, 0);
        using (var wait = new SafeWaitHandle(evt, false))
            Console.WriteLine(WaitForSingleObject(wait, 0) == 0);
        Console.WriteLine(CloseHandle(evt));

        nint primary = MonitorFromWindow(0, 1);
        var monitor = new Monitor { Size = Marshal.SizeOf<Monitor>(), Device = "initial" };
        var inline = new InlineMonitor { Size = sizeof(InlineMonitor) };
        Console.WriteLine(monitor.Size == inline.Size && inline.Size == 104);
        Console.WriteLine(GetMonitorInfo(primary, ref monitor));
        Console.WriteLine(GetMonitorInfoW(primary, ref inline));
        Console.WriteLine(!string.IsNullOrEmpty(monitor.Device) && monitor.Device == new string(inline.Device));
        var entry = new WindowClass
        {
            Size = (uint)Marshal.SizeOf<WindowClass>(),
            Instance = GetModuleHandle(null),
            Name = "Dn2CppOfflineRegistration",
            Callback = Procedure
        };
        Console.WriteLine(entry.Size == (IntPtr.Size == 8 ? 80 : 48) &&
            entry.Instance != 0 && RegisterClassExW(ref entry) != 0);
        Console.WriteLine(UnregisterClassW(entry.Name, entry.Instance));
        CheckCalls(entry.Callback);
        GC.KeepAlive(entry.Callback);
        if (!CreatePipe(out nint read, out nint write, 0, 0)) throw new InvalidOperationException();
        using (var receiver = new SafePipeHandle(read, true))
        using (var sender = new SafePipeHandle(write, true))
        {
            GC.Collect();
            Console.WriteLine(PipeInfo(receiver, out _) && PipeInfo(sender, out _));
        }
        Console.WriteLine(!GetHandleInformation(read, out _) && !GetHandleInformation(write, out _));
        using (var fence = new AutoResetEvent(false))
        using (var ready = new ManualResetEvent(false))
        {
            nint token = fence.SafeWaitHandle.DangerousGetHandle();
            Console.WriteLine(GetHandleInformation(token, out _) && SetEvent(token) &&
                fence.WaitOne(500) && !fence.WaitOne(0));
            Console.WriteLine(SetEvent(ready.SafeWaitHandle.DangerousGetHandle()) &&
                ready.WaitOne(500) && ready.WaitOne(0));
            ready.Reset();
            fence.Set();
            Console.WriteLine(WaitHandle.WaitAny([ready, fence], 500) == 1);
            ready.Set();
            fence.Set();
            Console.WriteLine(WaitHandle.WaitAll([ready, fence], 500));
            var safe = fence.SafeWaitHandle;
            bool held = false;
            safe.DangerousAddRef(ref held);
            fence.Dispose();
            Console.WriteLine(held && GetHandleInformation(token, out _));
            safe.DangerousRelease();
            Console.WriteLine(!GetHandleInformation(token, out _));
        }
        Console.WriteLine("interop end");
    }
}
