using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

// The native caller supplies fields at offset four in eight-byte-aligned storage.
// Keeping these operations in one method also exercises the generated Volatile
// accesses alongside the runtime's Interlocked and floating-point helpers.
static class Armv6Atomics
{
    [UnmanagedCallersOnly(EntryPoint = "VerifyArmv6Atomics")]
    public static unsafe int Verify(long* signed, ulong* unsigned, double* real) =>
        Check(ref *signed, ref *unsigned, ref *real);

    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static int Check(ref long signed, ref ulong unsigned, ref double real)
    {
        Volatile.Write(ref signed, long.MaxValue);
        if (Volatile.Read(ref signed) != long.MaxValue || Interlocked.Increment(ref signed) != long.MinValue) return 1;
        if (Interlocked.CompareExchange(ref signed, 50, 1) != long.MinValue || Interlocked.Read(ref signed) != long.MinValue) return 2;
        if (Interlocked.CompareExchange(ref signed, 50, long.MinValue) != long.MinValue || Volatile.Read(ref signed) != 50) return 3;
        if (Interlocked.Exchange(ref signed, 0x1000000FF) != 50 || Interlocked.And(ref signed, 0x10000000F) != 0x1000000FF) return 4;
        if (Interlocked.Or(ref signed, 0x80000000L) != 0x10000000F || Interlocked.Read(ref signed) != 0x18000000F) return 5;
        Volatile.Write(ref unsigned, 0xFEDCBA9876543210UL);
        if (Volatile.Read(ref unsigned) != 0xFEDCBA9876543210UL || Interlocked.Add(ref unsigned, 1UL) != 0xFEDCBA9876543211UL) return 6;
        Volatile.Write(ref real, -0.0);
        if (BitConverter.DoubleToInt64Bits(Interlocked.CompareExchange(ref real, 1, 0)) != long.MinValue) return 7;
        if (BitConverter.DoubleToInt64Bits(Volatile.Read(ref real)) != long.MinValue) return 8;
        const long bits = 0x7FF8000000000123;
        double nan = BitConverter.Int64BitsToDouble(bits);
        if (BitConverter.DoubleToInt64Bits(Interlocked.Exchange(ref real, nan)) != long.MinValue) return 9;
        if (BitConverter.DoubleToInt64Bits(Interlocked.CompareExchange(ref real, 2, nan)) != bits) return 10;
        return Volatile.Read(ref real) == 2 ? 0 : 11;
    }
}
