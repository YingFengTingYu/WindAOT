using System.Buffers.Binary;
using System.Numerics;

static class Program
{
    private static void Pair(long x, long y)
    {
        var product = (Int128)x * y;
        Console.WriteLine((long)(product >> 64));
        Console.WriteLine((ulong)product);
        var hi = Math.BigMul(x, y, out long lo);
        Console.WriteLine(hi == (long)(product >> 64) && lo == (long)product);
        UInt128 n = ((UInt128)(ulong)x << 64) | (ulong)y;
        var div = UInt128.DivRem(n, (UInt128)(ulong)(y | 1));
        Console.WriteLine((ulong)div.Quotient ^ (ulong)(div.Quotient >> 64));
        Console.WriteLine((ulong)div.Remainder);
        var signed = product % (((Int128)1 << 66) - 1);
        Console.WriteLine((long)signed);
        Console.WriteLine(BitOperations.PopCount((ulong)x));
        Console.WriteLine(BitOperations.RotateLeft((ulong)x, (int)y));
        Console.WriteLine(BitOperations.Log2((ulong)y));
    }

    private static void Multiword()
    {
        var stack = new Stack<BigInteger>();
        BigInteger divisor = ((BigInteger)1 << 91) - 13;
        for (int bits = 30; bits <= 200; bits += 17)
        {
            BigInteger value = ((BigInteger)1 << bits) + ((BigInteger)1 << (bits / 3)) + 47;
            value = (bits & 1) != 0 ? -value : value;
            stack.Push(value);
            Console.WriteLine(value.GetBitLength());
            Console.WriteLine(value.IsEven);
            Console.WriteLine((long)(value >> (bits - 7)));
            var fit = (Int128)BigInteger.DivRem(value, divisor, out var remainder);
            Console.WriteLine((long)(fit >> 64));
            Console.WriteLine((ulong)fit);
            Console.WriteLine((long)((Int128)remainder >> 64));
            Console.WriteLine((ulong)(Int128)remainder);
            Console.WriteLine(value == divisor * (BigInteger)fit + remainder);
            var little = value.ToByteArray(isUnsigned: false, isBigEndian: false);
            var big = value.ToByteArray(isUnsigned: false, isBigEndian: true);
            Console.WriteLine(little.Length);
            for (int i = 0; i < little.Length; ++i)
            {
                if (little[i] != big[big.Length - i - 1]) throw new InvalidOperationException();
                Console.WriteLine((int)little[i]);
            }
            Console.WriteLine(new BigInteger(little, isUnsigned: false, isBigEndian: false) == value);
            Console.WriteLine(new BigInteger(big, isUnsigned: false, isBigEndian: true) == value);
        }
        while (stack.Count != 0)
        {
            GC.Collect();
            var top = stack.Peek();
            Console.WriteLine(top == stack.Pop());
            Console.WriteLine(top.GetBitLength());
        }
        try { stack.Pop(); }
        catch (InvalidOperationException) { Console.WriteLine("empty stack"); }
    }

    private static void Main()
    {
        WideArithmetic.Check();
        Multiword();
        Span<byte> bytes = stackalloc byte[17];
        var target = bytes.Slice(1);
        UInt128 value = ((UInt128)0xFEDCBA9876543210 << 64) | 0x0123456789ABCDEF;
        BinaryPrimitives.WriteUInt128LittleEndian(target, value);
        Console.WriteLine(bytes[1]);
        Console.WriteLine(bytes[16]);
        Console.WriteLine(BinaryPrimitives.TryReadUInt128LittleEndian(target, out var read) && read == value);
        Console.WriteLine(BinaryPrimitives.ReadUInt128BigEndian(target) == BinaryPrimitives.ReverseEndianness(value));
        Console.WriteLine(BinaryPrimitives.TryWriteInt128BigEndian(target, (Int128)value));
        Console.WriteLine(BinaryPrimitives.TryReadInt128BigEndian(target, out var signed) && signed == (Int128)value);
        Console.WriteLine(BinaryPrimitives.ReadInt128LittleEndian(target) == BinaryPrimitives.ReverseEndianness(signed));
        Console.WriteLine(BinaryPrimitives.TryReadInt128BigEndian(target.Slice(1), out signed) || signed != 0);

        long[] values = [0, 1, -3, -1, long.MinValue, long.MaxValue, 0x1234567890abcdefL];
        foreach (var x in values)
            foreach (var y in values) Pair(x, y);
        float[] floats = [0, -0f, 0.001f, -999, 1.5f, 65504, 65536];
        foreach (float f in floats) Console.WriteLine((float)(Half)f == f);
        var map = new Dictionary<(int, string), string> { [(1, "a")] = "found" };
        Console.WriteLine(map[(1, "a")]);
        Console.WriteLine(typeof(Program).Name);
        Console.WriteLine(typeof(Program) == typeof(Program));
    }
}
