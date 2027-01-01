using System.Runtime.CompilerServices;

ulong digest = 0;
ulong[] values = [0, 1, 2, int.MaxValue, uint.MaxValue, 1UL << 32, long.MaxValue,
                  1UL << 63, (1UL << 63) + 1, ulong.MaxValue - 1, ulong.MaxValue];
foreach (ulong a in values)
    foreach (ulong b in values) Check(a, b);

var random = new Random(37);
for (int i = 0; i < 10000; ++i)
    Check((ulong)random.NextInt64() * 2 + (uint)(i & 1), (ulong)random.NextInt64() * 2 + (uint)(i & 2) / 2);

// Use fixed words independent of the Int128 implementation. The result
// location can alias either input, including an interior managed byref.
CheckAliases(0xfedcba9876543210UL, 0x0123456789abcdefUL);

// The low output is a managed byref, including for the intrinsic forms.
try { StoreSigned(34, 35); throw new Exception("Signed null store did not throw"); }
catch (NullReferenceException) { }
try { StoreUnsigned(34, 35); throw new Exception("Unsigned null store did not throw"); }
catch (NullReferenceException) { }
Console.WriteLine(digest);

void Check(ulong a, ulong b)
{
    ulong high = Math.BigMul(a, b, out ulong low);
    long signedHigh = Math.BigMul((long)a, (long)b, out long signedLow);
    UInt128 wide = (UInt128)a * b;
    Int128 signed = (Int128)(long)a * (long)b;
    if (high != (ulong)(wide >> 64) || low != (ulong)wide ||
        signedHigh != (long)(signed >> 64) || signedLow != (long)signed)
        throw new Exception("Wrong product");
    digest = unchecked(((digest * 1000003 + high) * 1000003 + (ulong)signedHigh) * 1000003 + low);
}

[MethodImpl(MethodImplOptions.NoInlining)]
static long StoreSigned(long a, long b) => Math.BigMul(a, b, out Unsafe.NullRef<long>());

[MethodImpl(MethodImplOptions.NoInlining)]
static ulong StoreUnsigned(ulong a, ulong b) => Math.BigMul(a, b, out Unsafe.NullRef<ulong>());

[MethodImpl(MethodImplOptions.NoInlining)]
static void CheckAliases(ulong a, ulong b)
{
    const ulong low = 0x2236d88fe5618cf0UL;
    const ulong high = 0x0121fa00ad77d742UL;
    long signed = (long)a;
    if (Math.BigMul(signed, (long)b, out signed) != -0x14b66dc33f6adL || signed != (long)low)
        throw new Exception("Signed aliased output");
    ulong[] slots = [a, b];
    if (Math.BigMul(slots[0], slots[1], out slots[1]) != high || slots[1] != low || slots[0] != a)
        throw new Exception("Unsigned aliased array output");
    if (Math.BigMul(a, b, out a) != high || a != low)
        throw new Exception("Unsigned aliased output");
}
