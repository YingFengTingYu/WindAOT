using System;
using System.Globalization;
using System.Runtime.Intrinsics.X86;

// Compare stdout byte-for-byte with CoreCLR on x64. Each division reports
// both result words or the exception kind, without a checksum collision.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
if (!X86Base.X64.IsSupported) throw new PlatformNotSupportedException();

static void Check(ulong lo, ulong hi, ulong divisor)
{
    try
    {
        var (q, r) = X86Base.X64.DivRem(lo, hi, divisor);
        Console.WriteLine(q);
        Console.WriteLine(r);
    }
    catch (DivideByZeroException) { Console.WriteLine("zero"); }
    catch (OverflowException) { Console.WriteLine("overflow"); }
    try
    {
        var (q, r) = X86Base.X64.DivRem(lo, (long)hi, (long)divisor);
        Console.WriteLine(q);
        Console.WriteLine(r);
    }
    catch (DivideByZeroException) { Console.WriteLine("zero"); }
    catch (OverflowException) { Console.WriteLine("overflow"); }
}

static void Boundaries(ulong d)
{
    ulong[] ends = [0, 1, uint.MaxValue, 1UL << 32, long.MaxValue, 1UL << 63, ulong.MaxValue];
    foreach (ulong lo in ends)
    {
        foreach (ulong hi in ends) Check(lo, hi, d);
        Check(lo, d - 1, d);
        Check(lo, d, d);
        Check(lo, d + 1, d);
        Check(lo, d / 2, d);
    }
}

for (int shift = 0; shift < 64; ++shift)
{
    ulong power = 1UL << shift;
    Boundaries(power - 1);
    Boundaries(power);
    Boundaries(power + 1);
}
Boundaries(ulong.MaxValue);
// Exercise a trial digit of 2^32 + 1 and a deficit just above the divisor.
Boundaries(0x80000000ffffffff);
Check(0, 0x80000000, 0x80000000ffffffff);

static ulong Next(ref ulong state)
{
    state ^= state << 13;
    state ^= state >> 7;
    state ^= state << 17;
    return state;
}

ulong state = 0xbad5eed52;
for (int i = 0; i < 65536; ++i)
{
    ulong lo = Next(ref state), hi = Next(ref state), d = Next(ref state);
    Check(lo, hi, d);
    Check(lo, hi % d, d);
    int shift = i & 63;
    d = (d >> shift) | (1UL << (63 - shift));
    Check(lo, hi % d, d);
    Check(~lo + 1, ~(hi % d) + (lo == 0 ? 1UL : 0UL), d);
}
