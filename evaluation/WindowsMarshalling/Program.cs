using System.Runtime.InteropServices;
using System.Text;

static class Program
{
    [StructLayout(LayoutKind.Sequential)]
    struct FileTime { public uint Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Flag { public byte Before; public bool Value; public byte After, More, Tail; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    struct MonitorA
    {
        public int Size;
        public Rect Area, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
    sealed class MonitorW
    {
        public int Size = Marshal.SizeOf<MonitorW>();
        public Rect Area, Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string? Device;
    }

    [StructLayout(LayoutKind.Explicit)]
    struct DecimalOverlay
    {
        [FieldOffset(0)] public decimal Number;
        [FieldOffset(0)] public short Reserved;
        [FieldOffset(8)] public long Low;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate bool MonitorProc(nint monitor, nint dc, ref Rect area, nint state);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int TextLength([MarshalAs(UnmanagedType.LPWStr)] string value);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate int BufferLength(ushort[] value);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern nint GetCurrentProcess();
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern bool IsWow64Process(nint process, out bool wow);
    [DllImport("kernel32.dll", ExactSpelling = true, EntryPoint = "IsWow64Process")]
    static extern bool RawWow(nint process, out int wow);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    static extern void GetSystemTimeAsFileTime([In, Out, MarshalAs(UnmanagedType.LPArray)] FileTime[] value);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern bool EnumDisplayMonitors(nint dc, nint clip,
        [MarshalAs(UnmanagedType.FunctionPtr)] MonitorProc callback, nint state);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern bool GetMonitorInfoA(nint monitor, ref MonitorA data);
    [DllImport("user32.dll", ExactSpelling = true)]
    static extern bool GetMonitorInfoW(nint monitor, [In, Out] MonitorW data);
    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    static extern bool GetMonitorInfo(nint monitor, [In, Out] MonitorW data);
    [DllImport("ole32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int StringFromGUID2([MarshalAs(UnmanagedType.LPStruct)] Guid value, StringBuilder text, int capacity);
    [DllImport("oleaut32.dll", ExactSpelling = true)]
    static extern int VarDecCmp(ref DecimalOverlay left, ref DecimalOverlay right);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern nint GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern nint GetProcAddress(nint module, string name);

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
    }

    static void Main()
    {
        var flag = new Flag { Before = 11, After = 12, More = 13, Tail = 14, Value = true };
        nint process = GetCurrentProcess();
        Check(IsWow64Process(process, out flag.Value), "boolean status");
        Check(RawWow(process, out int expected) && flag.Value == (expected != 0), "boolean");
        Check(flag.Before == 11 && flag.After == 12 && flag.More == 13 && flag.Tail == 14, "field width");
        var times = new FileTime[2];
        times[1].High = 91;
        GetSystemTimeAsFileTime(times);
        Check(times[0].High != 0 && times[1].High == 91, "array stride");
        Console.WriteLine("Native field widths passed");

        var value = new Guid("abcdef01-4567-4a93-93ab-ffbca7654321");
        var text = new StringBuilder(48);
        Check(StringFromGUID2(value, text, 48) == 39 && new Guid(text.ToString()) == value, "GUID");
        var smaller = new DecimalOverlay { Number = -12.50m };
        var larger = new DecimalOverlay { Number = 3.25m };
        Check(VarDecCmp(ref smaller, ref larger) == 0 && VarDecCmp(ref larger, ref smaller) == 2, "decimal union");
        Console.WriteLine("GUID and decimal passed");

        nint address = GetProcAddress(GetModuleHandleW("kernel32.dll"), "lstrlenW");
        Check(address != 0, "resolve");
        var length = Marshal.GetDelegateForFunctionPointer<TextLength>(address);
        var buffer = Marshal.GetDelegateForFunctionPointer<BufferLength>(address);
        Check(length("hello世界") == 7 && buffer(new ushort[] { 65, 66, 67, 0 }) == 3, "function call");
        Console.WriteLine("Function pointer inputs passed");

        nint first = 0;
        Check(EnumDisplayMonitors(0, 0, (nint monitor, nint dc, ref Rect area, nint state) =>
        {
            if (first == 0 && area.Right > area.Left && state == 37) first = monitor;
            return true;
        }, 37) && first != 0, "callback");
        var narrow = new MonitorA { Size = Marshal.SizeOf<MonitorA>() };
        var wide = new MonitorW();
        Check(narrow.Size == 72 && wide.Size == 104, "native sizes");
        Check(GetMonitorInfoA(first, ref narrow) && GetMonitorInfoW(first, wide), "read monitor");
        Check(!string.IsNullOrEmpty(wide.Device) && narrow.Device == wide.Device && narrow.Area.Left == wide.Area.Left, "fixed strings");
        var automatic = new MonitorW();
        Check(GetMonitorInfo(first, automatic) && automatic.Device == wide.Device
            && automatic.Area.Left == wide.Area.Left && automatic.Work.Bottom == wide.Work.Bottom, "Auto must select W");
        Console.WriteLine("Callback and formatted class passed");
    }
}
