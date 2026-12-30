using System.Runtime.InteropServices;

static unsafe class Program
{
    enum Tag : byte { Top = 255, High = 128 }
    enum Delta : short { Low = -32768, Step = -129 }

    [DllImport("CalliProbe", EntryPoint = "lookup", ExactSpelling = true, CallingConvention = CallingConvention.Cdecl)]
    static extern nint Lookup(int id);

    static byte Managed(byte a, short b) => unchecked((byte)(a - b));

    static void Check(long value, long expected)
    {
        Console.WriteLine(value);
        if (value != expected)
            throw new InvalidOperationException($"Expected {expected}, got {value}");
    }

    static void Main()
    {
        var add8 = (delegate* unmanaged[Cdecl]<byte, byte, byte>)Lookup(0);
        var half8 = (delegate* unmanaged[Cdecl]<sbyte, sbyte>)Lookup(1);
        var add16 = (delegate* unmanaged<ushort, ushort, ushort>)Lookup(2);
        var half16 = (delegate* unmanaged<short, short>)Lookup(3);
        var tag = (delegate* unmanaged[Cdecl]<Tag, Delta, Tag>)Lookup(4);
        var delta = (delegate* unmanaged[Cdecl]<Delta, Tag, Delta>)Lookup(5);
        var wide = (delegate* unmanaged[Cdecl]<long, ulong, long>)Lookup(6);
        delegate* managed<byte, short, byte> managed = &Managed;

        Check(add8(255, 1), 0);
        Check(add8(254, 1), 255);
        Check(half8(-128), -64);
        Check(add16(65535, 1), 0);
        Check(add16(32768, 32767), 65535);
        Check(half16(-32768), -16384);
        Check((byte)tag(Tag.Top, Delta.Step), 128);
        Check((short)delta(Delta.Low, Tag.High), -32640);
        Check(wide(-0x200000000L, 0x8000000000000000UL), -0x180000000L);
        Check(managed(255, -129), 128);
    }
}
