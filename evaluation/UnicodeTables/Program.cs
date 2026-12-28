using System.Globalization;
using System.Runtime.CompilerServices;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Dump(string value)
    {
        Console.WriteLine(value.Length);
        int result = 17;
        foreach (char ch in value)
            result = unchecked(result * 31 + ch);
        Console.WriteLine(result);
    }

    static void Main()
    {
        var data = new char[65536];
        for (int i = 0; i < data.Length; ++i)
            data[i] = (char)i;
        string bmp = new(data);
        Dump(bmp.ToUpperInvariant());
        Dump(bmp.ToLowerInvariant());
        string pair = "iI\u0130\u0131\u00e4\u03a3\U00010400\U00010428";
        Dump(pair.ToUpperInvariant());
        Dump(pair.ToLowerInvariant());

        // Numeric graphemes have an independent two-byte index and an
        // eight-byte value table. Compare their bit patterns exactly.
        foreach (char c in new[] { 'Q', '0', '9', '\u00bc', '\u00bd', '\u0665', '\u0be7',
            '\u0f33', '\u2163', '\u2182', '\u4e00', '\u4e07', '\uff18' })
            Console.WriteLine(BitConverter.DoubleToInt64Bits(CharUnicodeInfo.GetNumericValue(c)));
        Console.WriteLine(BitConverter.DoubleToInt64Bits(CharUnicodeInfo.GetNumericValue("\U0001d7d6", 0)));

        // Ordinary unaligned and indirect reads must keep native byte order.
        Span<byte> buf = stackalloc byte[5];
        buf[1] = 0x12;
        buf[2] = 0x34;
        ushort native = BitConverter.IsLittleEndian ? (ushort)0x3412 : (ushort)0x1234;
        Console.WriteLine(Unsafe.ReadUnaligned<ushort>(ref buf[1]) == native);
        short v = -7993;
        ref short alias = ref v;
        Console.WriteLine(alias == -7993);
    }
}
