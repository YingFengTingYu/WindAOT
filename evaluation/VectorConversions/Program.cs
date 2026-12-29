using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Convert(uint bits)
    {
        var raw = Vector128.Create(bits);
        var fp = raw.AsSingle();
        var a = Vector128.ConvertToSingle(raw.AsInt32()).AsUInt32().GetElement(0);
        var b = Vector128.ConvertToSingle(raw).AsUInt32().GetElement(0);
        var c = Vector128.ConvertToInt32(fp).AsUInt32().GetElement(0);
        var d = Vector128.ConvertToUInt32(fp).AsUInt32().GetElement(0);
        var e = Vector128.ConvertToInt32Native(fp).AsUInt32().GetElement(0);
        var f = Vector128.ConvertToUInt32Native(fp).AsUInt32().GetElement(0);
        Console.WriteLine($"{bits:x8} {a:x8} {b:x8} {c:x8} {d:x8} {e:x8} {f:x8}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Convert(ulong bits)
    {
        var raw = Vector128.Create(bits);
        var fp = raw.AsDouble();
        var a = Vector128.ConvertToDouble(raw.AsInt64()).AsUInt64().GetElement(0);
        var b = Vector128.ConvertToDouble(raw).AsUInt64().GetElement(0);
        var c = Vector128.ConvertToInt64(fp).AsUInt64().GetElement(0);
        var d = Vector128.ConvertToUInt64(fp).AsUInt64().GetElement(0);
        var e = Vector128.ConvertToInt64Native(fp).AsUInt64().GetElement(0);
        var f = Vector128.ConvertToUInt64Native(fp).AsUInt64().GetElement(0);
        Console.WriteLine($"{bits:x16} {a:x16} {b:x16} {c:x16} {d:x16} {e:x16} {f:x16}");
    }

    static void Main()
    {
        foreach (var bits in new uint[]
        {
            0x00000000, 0x80000000, 0x00000001, 0x80000001,
            0x01000001, 0x01000003, 0x7fffffff, 0xffffffff,
            0x3f800000, 0xbf800000, 0x3ff33333, 0xbff33333,
            0xbf000000, 0x4effffff, 0x4f000000, 0x4f000001,
            0x4f7fffff, 0x4f800000, 0x4f800001, 0xcf000000,
            0xcf000001, 0x7f800000, 0xff800000, 0x7fc01234,
            0xffc12345, 0x7fa00001, 0x7f7fffff, 0xff7fffff,
            0x80000081, 0x80808081, 0x8f800001, 0xffffff7f,
        })
            Convert(bits);

        foreach (var bits in new ulong[]
        {
            0x0000000000000000, 0x8000000000000000, 0x0000000000000001, 0x8000000000000001,
            0x0020000000000001, 0x0020000000000003, 0x7fffffffffffffff, 0xffffffffffffffff,
            0x3ff0000000000000, 0xbff0000000000000, 0x3ffe666666666666, 0xbffe666666666666,
            0xbfe0000000000000, 0x43dfffffffffffff, 0x43e0000000000000, 0x43e0000000000001,
            0x43efffffffffffff, 0x43f0000000000000, 0x43f0000000000001, 0xc3e0000000000000,
            0xc3e0000000000001, 0x7ff0000000000000, 0xfff0000000000000, 0x7ff8123400000000,
            0xfff9123456789abc, 0x7ff4000000000001, 0x7fefffffffffffff, 0xffefffffffffffff,
            0x8000000000000401, 0x8080808080808401, 0x8ff8000000000401, 0xfffffffffffffbff,
        })
            Convert(bits);
    }
}
