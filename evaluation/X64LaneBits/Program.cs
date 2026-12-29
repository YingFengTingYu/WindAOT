using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

static unsafe class Program
{
    static void Check(bool ok, string operation)
    {
        if (!ok) throw new Exception(operation);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Broadcast(ulong bits)
    {
        var input = Vector128.Create(bits, ~bits).AsDouble();
        var copy = Avx2.BroadcastScalarToVector128(input).AsUInt64();
        Check(copy.GetElement(0) == bits && copy.GetElement(1) == bits, "broadcast bits");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Masks(uint x, uint y)
    {
        var lanes = Vector256.Create(x, 1u, 2u, 3u, y, 5u, 6u, 7u);
        Check(Avx2.ConvertToInt32(lanes.AsInt32()) == unchecked((int)x), "signed low lane");
        Check(Avx2.ConvertToUInt32(lanes) == x, "unsigned low lane");
        Check(Bmi1.AndNot(x, y) == 0x0ca144e8 && Bmi1.AndNot(y, x) == 0x52581011, "andnot32");
        ulong a = ((ulong)x << 32) | y;
        ulong b = ((ulong)y << 32) | x;
        Check(Bmi1.X64.AndNot(a, b) == 0x0ca144e852581011UL &&
              Bmi1.X64.AndNot(b, a) == 0x525810110ca144e8UL, "andnot64");
    }

    static void Stored(byte* data, uint expected)
    {
        for (int i = 0; i < 16; i++)
            Check(data[i] == (i is >= 1 and <= 4 ? (byte)(expected >> (8 * (i - 1))) : 0xca), "store footprint");
    }

    static void Unaligned()
    {
        long* words = stackalloc long[2];
        byte* data = (byte*)words;
        for (int i = 0; i < 16; i++) data[i] = 0xca;
        byte* p = data + 1;
        Check(((nuint)p & 3) != 0, "unaligned address");
        p[0] = 0x80; p[1] = 0xff; p[2] = 0x7f; p[3] = 0xf1;
        var u = Sse2.LoadScalarVector128((uint*)p);
        var s = Sse2.LoadScalarVector128((int*)p);
        Check(u.GetElement(0) == 0xf17fff80u && s.GetElement(0) == -243269760, "unaligned load");
        for (int i = 1; i < 4; i++)
            Check(u.GetElement(i) == 0 && s.GetElement(i) == 0, "zero upper lanes");

        var unsigned64 = Avx2.ConvertToVector256Int64(p);
        var signed64 = Avx2.ConvertToVector256Int64((sbyte*)p);
        var unsigned32 = Sse41.ConvertToVector128Int32(p);
        var signed32 = Sse41.ConvertToVector128Int32((sbyte*)p);
        for (int i = 0; i < 4; i++)
        {
            int value = p[i];
            int signed = value < 128 ? value : value - 256;
            Check(unsigned64.GetElement(i) == value && signed64.GetElement(i) == signed, "byte to long");
            Check(unsigned32.GetElement(i) == value && signed32.GetElement(i) == signed, "byte to int");
        }
        var pair = Sse41.ConvertToVector128Int64(p);
        var signedPair = Sse41.ConvertToVector128Int64((sbyte*)p);
        Check(pair.GetElement(0) == 128 && pair.GetElement(1) == 255, "byte pair to long");
        Check(signedPair.GetElement(0) == -128 && signedPair.GetElement(1) == -1, "sbyte pair to long");
        var lo = Sse41.ConvertToVector128Int64((short*)p);
        var hi = Sse41.ConvertToVector128Int64((ushort*)p);
        Check(lo.GetElement(0) == -128 && lo.GetElement(1) == -3713, "short to long");
        Check(hi.GetElement(0) == 0xff80 && hi.GetElement(1) == 0xf17f, "ushort to long");

        Sse2.StoreScalar((uint*)p, Vector128.Create(0x8456ab91u, 1u, 2u, 3u));
        Stored(data, 0x8456ab91u);
        Sse2.StoreScalar((int*)p, Vector128.Create(-2, 4, 5, 6));
        Stored(data, 0xfffffffeu);
    }

    static void Main()
    {
        if (!Avx2.IsSupported || !Sse41.IsSupported || !Sse2.IsSupported ||
            !Bmi1.IsSupported || !Bmi1.X64.IsSupported) throw new PlatformNotSupportedException();
        Broadcast(0x8000000000000000UL); // Negative zero.
        Broadcast(0xfff8123456789abcUL); // A negative quiet NaN with a payload.
        Masks(0xd35a9117, 0x8da3c5ee);
        Unaligned();
        Console.WriteLine("x64 scalar lanes passed");
    }
}
