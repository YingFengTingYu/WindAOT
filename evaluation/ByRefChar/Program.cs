using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class Program
{
    const string Native = "CharInterop";

    [DllImport(Native, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int exchange_wide(ref char unit, int replacement);

    [DllImport(Native, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int same_unit(ref char a, ref char b);

    [DllImport(Native, CharSet = CharSet.Unicode, ExactSpelling = true)]
    static extern int write_wide(out char unit);

    [DllImport(Native, CharSet = CharSet.Auto, ExactSpelling = true)]
    static extern int exchange_auto(ref char unit, int replacement);

    [DllImport(Native, CharSet = CharSet.Ansi, EntryPoint = "exchange_wide", ExactSpelling = true)]
    static extern int ForceU2([MarshalAs(UnmanagedType.U2)] ref char unit, int replacement);

    [DllImport(Native, EntryPoint = "exchange_wide", ExactSpelling = true)]
    static extern int ForceI2([MarshalAs(UnmanagedType.I2)] ref char unit, int replacement);

    [DllImport(Native, CharSet = CharSet.Unicode, EntryPoint = "exchange_narrow", ExactSpelling = true)]
    static extern int ForceU1([MarshalAs(UnmanagedType.U1)] ref char unit, int replacement);

    [DllImport(Native, CharSet = CharSet.Ansi, ExactSpelling = true)]
    static extern int exchange_narrow(ref char unit, int replacement);

    [DllImport(Native, CharSet = CharSet.Ansi, EntryPoint = "exchange_narrow", ExactSpelling = true)]
    static extern int NarrowIn([In] ref char unit, int replacement);

    [DllImport(Native, ExactSpelling = true)]
    static extern int write_narrow(out char unit);

    sealed class Cell { public char Field; }

    [StructLayout(LayoutKind.Sequential)]
    struct Pair { public int Count; public float Weight; }

    [DllImport(Native, ExactSpelling = true)]
    static extern ref Pair pair_address();

    static void Check(bool ok, string name)
    {
        if (!ok) throw new Exception(name);
        Console.WriteLine("PASS " + name);
    }

    static int Main()
    {
        char local = '\u4E2D';
        Check(exchange_wide(ref local, 0xFFFD) == 0x4E2D && local == '\uFFFD', "local wide");
        Check(same_unit(ref local, ref local) == 0xD834 && local == '\uD834', "alias and surrogate");
        Check(write_wide(out char unit) == 1 && unit == '\uFFFE', "out wide");
        var field = new Cell { Field = '\uFFFF' };
        Check(exchange_wide(ref field.Field, 0) == 65535 && field.Field == 0, "field wide");
        var buffer = new[] { '\u3344', '\u5060', '\u7788' };
        Check(exchange_wide(ref buffer[1], 0xF321) == 0x5060 && buffer[1] == '\uF321'
            && buffer[0] == '\u3344' && buffer[2] == '\u7788', "array boundaries");
        Check(exchange_wide(ref Unsafe.NullRef<char>(), 0) == -1, "null wide");
        Check(ForceU2(ref buffer[1], 0xE143) == 0xF321 && buffer[1] == '\uE143', "explicit U2");
        Check(ForceI2(ref buffer[1], 0x8001) == 0xE143 && buffer[1] == '\u8001', "explicit I2");
        local = OperatingSystem.IsWindows() ? '\u8060' : 'Y';
        int expected = local;
        Check(exchange_auto(ref local, 'A') == expected && local == 'A', "auto uses target charset");
        Check(exchange_narrow(ref local, 'B') == 'A' && local == 'B', "ANSI copy back");
        Check(NarrowIn(ref local, 'C') == 'B' && local == 'B', "ANSI in only");
        Check(ForceU1(ref local, 'x') == 'B' && local == 'x', "explicit U1");
        Check(write_narrow(out unit) == 1 && unit == 'w', "out ANSI");
        ref Pair data = ref pair_address();
        Check(data.Count == 13 && data.Weight == 5.5f, "blittable byref return");
        data.Count = 28;
        data.Weight = -2.25f;
        Check(pair_address().Count == 28 && pair_address().Weight == -2.25f, "returned storage aliases");
        return 100;
    }
}
