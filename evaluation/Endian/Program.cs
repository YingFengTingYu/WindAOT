using System;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;

internal static class Program
{
    [StructLayout(LayoutKind.Explicit, Size = 8)]
    private struct Overlay
    {
        [FieldOffset(0)] public uint Word;
        [FieldOffset(0)] public byte First;
        [FieldOffset(2)] public ushort Half;
        [FieldOffset(4)] public int Tail;
    }

    private static int failures;

    private static unsafe void Set(ushort* p) => *p = 0x6789;

    private static unsafe short Modify(short value)
    {
        short* p = &value;
        *p = (short)(*p - 11);
        return value;
    }

    private static void Check(string name, bool ok)
    {
        Console.Write(name);
        Console.WriteLine(ok ? " pass" : " FAIL");
        if (!ok) failures++;
    }

    private static unsafe int Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        uint native = 0x11223344;
        bool little = *(byte*)&native == 0x44;
        Console.WriteLine(little ? "memory LE" : "memory BE");
        Check("BitConverter", BitConverter.IsLittleEndian == little);
        Overlay data = new Overlay { Word = native, Tail = -7 };
        Check("overlap", sizeof(Overlay) == 8 && data.First == (little ? 0x44 : 0x11)
            && data.Half == (little ? 0x1122 : 0x3344) && data.Tail == -7);
        data.Half = 0x6789;
        Check("field write", data.Word == (little ? 0x67893344u : 0x11226789u) && data.Tail == -7);

        ushort[] shorts = { 0x1122, 0x3344, 0x5566, 0x7788 };
        uint[] words = { 0x11223344, 0x55667788, 0x99aabbcc, 0xddeeff00 };
        long[,] table = { { 0x0102030405060708, 23 }, { -7, 40 } };
        float[] floats = { 0.25f, 1.25f, -1.5f, 1000.0f };
        Check("RVA ushort[]", shorts[0] == 0x1122 && shorts[3] == 0x7788);
        Check("RVA uint[]", words[0] == 0x11223344 && words[3] == 0xddeeff00);
        Check("RVA long[,]", table[0, 0] == 0x0102030405060708 && table[1, 0] == -7);
        Check("RVA float[]", floats[0] == 0.25f && floats[2] == -1.5f);
        ReadOnlySpan<uint> span = [0x11223344, 0x55667788, 0x99aabbcc, 0xddeeff00];
        ReadOnlySpan<byte> bytes = [0x44, 0x33, 0x22, 0x11, 0x88, 0x77, 0x66, 0x55,
            0xcc, 0xbb, 0xaa, 0x99, 0, 0xff, 0xee, 0xdd];
        Check("RVA span", span[0] == 0x11223344 && span[3] == 0xddeeff00);
        Check("shared blob bytes", bytes[0] == 0x44 && bytes[15] == 0xdd);
        Check("read LE", BinaryPrimitives.ReadUInt32LittleEndian(bytes) == native);
        Check("read BE", BinaryPrimitives.ReadUInt32BigEndian(bytes) == 0x44332211);
        Span<byte> target = stackalloc byte[17];
        BinaryPrimitives.WriteUInt64LittleEndian(target[1..], 0x1122334455667788);
        Check("write LE", target[1] == 0x88 && target[8] == 0x11);
        BinaryPrimitives.WriteUInt64BigEndian(target[1..], 0x1122334455667788);
        Check("write BE", target[1] == 0x11 && target[8] == 0x88);
        var wide = new Int128(0x1122334455667788, 0x99aabbccddeeff00);
        Check("Int128 storage", *(byte*)&wide == (little ? 0 : 0x11));
        BinaryPrimitives.WriteInt128LittleEndian(target[1..], wide);
        Check("write LE128", target[1] == 0 && target[8] == 0x99 && target[9] == 0x88 && target[16] == 0x11);
        BinaryPrimitives.WriteInt128BigEndian(target[1..], wide);
        Check("write BE128", target[1] == 0x11 && target[8] == 0x88 && target[9] == 0x99 && target[16] == 0);
        Check("read BE128", BinaryPrimitives.ReadInt128BigEndian(target[1..]) == wide);
        Check("try read", BinaryPrimitives.TryReadUInt16BigEndian(bytes, out ushort part) && part == 0x4433);
        Check("short read", !BinaryPrimitives.TryReadUInt16LittleEndian(bytes[..1], out part) && part == 0);
        Check("try write", BinaryPrimitives.TryWriteInt16LittleEndian(target, -3)
            && target[0] == 0xfd && target[1] == 0xff);
        Check("short write", !BinaryPrimitives.TryWriteUInt64BigEndian(target[..1], 0) && target[0] == 0xfd);
        Check("wide multiply", Math.BigMul(1UL << 63, 3UL) == new UInt128(1, 1UL << 63));
        Check("generic conversion", Int128.CreateTruncating(-7L) == -7 && uint.CreateTruncating(wide) == 0xddeeff00);
        ushort local = 0x1234;
        Set(&local);
        Check("narrow local address", local == 0x6789);
        Check("narrow argument address", Modify(4) == -7);
        return failures;
    }
}
