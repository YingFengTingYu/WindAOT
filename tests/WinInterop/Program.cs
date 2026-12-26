using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;

static unsafe class Program
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern nint GetModuleHandle(string module);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, ExactSpelling = true)]
    private static extern nint GetProcAddress(nint module, string name);
    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();
    [DllImport("kernel32.dll")]
    private static extern void GetSystemTimeAsFileTime(out long time);
    private delegate bool EnumProc(nint name, uint flags, nint context);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool EnumSystemLocalesEx(EnumProc callback, uint flags, nint context, nint reserved);

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int NativeAdd(int x, int y) => x + y;

    private static bool Fails() => throw new ArgumentException();
    private static int Filter(int n)
    {
        try
        {
            if (n < 0) throw new InvalidOperationException();
            throw new ArgumentNullException();
        }
        catch (ArgumentException) when (n == 0) { return 1; }
        catch (Exception) when (Fails()) { return 2; }
        catch (ArgumentException) { return 3; }
        catch (InvalidOperationException) { return 4; }
    }

    private enum Interval : sbyte { Negative = -2, Low = 0, High = 5, Alias = High }

    static void Main()
    {
        ExtraInterop.Check();
        Console.WriteLine(Enum.IsDefined(Interval.Negative));
        Console.WriteLine(Enum.IsDefined((Interval)1));
        Console.WriteLine(Enum.IsDefined(Interval.Alias));
        byte* ascii = stackalloc byte[] { 65, 66, 0, 70, 0 };
        Console.WriteLine(Marshal.PtrToStringAnsi((nint)ascii));
        Console.WriteLine(Marshal.PtrToStringAnsi((nint)ascii, 4) == "AB\0F");
        Console.WriteLine(Marshal.PtrToStringAnsi(0) == null);
        Console.WriteLine(Filter(-1) * 100 + Filter(0) * 10 + Filter(1));
        var table = new int[3, 4];
        table[1, 3] = 74;
        Console.WriteLine(table.Length + table.GetLength(0) + table[1, 3]);
        try { table[1, 4] = 12; }
        catch (IndexOutOfRangeException) { Console.WriteLine("bounds"); }
        delegate* unmanaged[Stdcall]<int, int, int> add = &NativeAdd;
        Console.WriteLine(add(-11, 53));
        var kernel = GetModuleHandle("kernel32.dll");
        var pid = (delegate* unmanaged[Stdcall]<uint>)GetProcAddress(kernel, "GetCurrentProcessId");
        Console.WriteLine(pid() == GetCurrentProcessId());
        GetSystemTimeAsFileTime(out long fileTime);
        Console.WriteLine(fileTime > 0);
        int hit = 0;
        EnumSystemLocalesEx((_, _, data) => { hit = (int)data; return false; }, 0, 38, 0);
        Console.WriteLine(hit);
    }
}
