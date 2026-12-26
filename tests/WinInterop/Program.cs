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
    [Flags]
    private enum Access : ulong { Read = 1, Write = 2, Édit = 4, Top = 1UL << 63 }
    private enum Signed : long { }

    private static object ParseBoxed(Type type, string text) => Enum.Parse(type, text, true);

    private static void ParseFailures<T>(string text) where T : struct
    {
        for (int i = 0; i < 2; ++i)
        {
            try
            {
                if (i == 0) _ = Enum.Parse<T>(text);
                else _ = Enum.Parse(typeof(T), text);
                Console.WriteLine("unexpected success");
            }
            catch (ArgumentNullException) { Console.WriteLine("null"); }
            catch (ArgumentException) { Console.WriteLine("invalid"); }
            catch (OverflowException) { Console.WriteLine("overflow"); }
        }
    }

    private static void ParseEnums()
    {
        Console.WriteLine((int)Enum.Parse<Interval>(" Negative "));
        Console.WriteLine((int)Enum.Parse<Interval>("-128"));
        Console.WriteLine((int)Enum.Parse<Interval>("+127"));
        Console.WriteLine((long)Enum.Parse<Signed>("-9223372036854775808"));
        Console.WriteLine((ulong)Enum.Parse<Access>("  rEaD, WRITE , édit, top ", true));
        Console.WriteLine((ulong)Enum.Parse<Access>("18446744073709551615"));
        Console.WriteLine((ulong)Enum.Parse<Access>("-0"));
        Console.WriteLine((int)(Interval)Enum.Parse(typeof(Interval), "Alias"));
        object bits = ParseBoxed(typeof(Access), "read, TOP");
        Console.WriteLine(bits.GetType() == typeof(Access));
        Console.WriteLine((ulong)(Access)bits);
        Console.WriteLine((int)(Interval)ParseBoxed(typeof(Interval), "negative"));
        Console.WriteLine((ulong)(Access)ParseBoxed(bits.GetType(), "18446744073709551615"));
        Console.WriteLine(Enum.TryParse<Access>("READ,write", true, out var flags) && (ulong)flags == 3);
        Console.WriteLine(!Enum.TryParse("Read,missing", out flags) && flags == 0);
        Console.WriteLine(!Enum.TryParse("18446744073709551616", out flags) && flags == 0);
        Console.WriteLine(!Enum.TryParse("read\0junk", true, out flags) && flags == 0);
        ParseFailures<Interval>("negative");
        ParseFailures<Interval>("128");
        ParseFailures<Interval>("-129");
        ParseFailures<Interval>("9999x");
        ParseFailures<Access>("-1");
        ParseFailures<Access>("18446744073709551616");
        ParseFailures<Access>("Read,");
        ParseFailures<Access>("Read, 2");
        ParseFailures<Access>("  ");
        ParseFailures<Access>(null!);
        ParseFailures<int>("1");
        try { _ = ParseBoxed(null!, "Read"); }
        catch (ArgumentNullException) { Console.WriteLine("null type"); }
    }

    static void Main()
    {
        ExtraInterop.Check();
        ParseEnums();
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
        Console.WriteLine(Environment.ProcessId == GetCurrentProcessId());
        GetSystemTimeAsFileTime(out long fileTime);
        Console.WriteLine(fileTime > 0);
        int hit = 0;
        EnumSystemLocalesEx((_, _, data) => { hit = (int)data; return false; }, 0, 38, 0);
        Console.WriteLine(hit);
    }
}
