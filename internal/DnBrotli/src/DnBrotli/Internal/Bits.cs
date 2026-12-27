// Port of the load/store and bit-scan macros from c/common/platform.h
// (brotli v1.2.1).
//
// Choices, per PORTING.md:
//   - The bit reservoir uses ulong on all targets: only the BROTLI_64_BITS
//     branches of the C are ported.
//   - The low bits of the reservoir hold the first byte in the stream.
//   - BROTLI_UNALIGNED_READ_FAST is treated as true (Unsafe.ReadUnaligned is
//     a plain load on every dn2cpp target).

using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Numerics;

namespace DnBrotli.Internal;

internal static unsafe class Bits
{
    /// <summary><c>BROTLI_UNALIGNED_LOAD16LE</c> (<c>BrotliUnalignedRead16</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ushort BROTLI_UNALIGNED_LOAD16LE(void* p)
    {
        ushort value = Unsafe.ReadUnaligned<ushort>(p);
        return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
    }

    /// <summary><c>BROTLI_UNALIGNED_LOAD32LE</c> (<c>BrotliUnalignedRead32</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint BROTLI_UNALIGNED_LOAD32LE(void* p)
    {
        uint value = Unsafe.ReadUnaligned<uint>(p);
        return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
    }

    /// <summary><c>BROTLI_UNALIGNED_LOAD64LE</c> (<c>BrotliUnalignedRead64</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static ulong BROTLI_UNALIGNED_LOAD64LE(void* p)
    {
        ulong value = Unsafe.ReadUnaligned<ulong>(p);
        return BitConverter.IsLittleEndian ? value : BinaryPrimitives.ReverseEndianness(value);
    }

    /// <summary><c>BROTLI_UNALIGNED_STORE64LE</c> (<c>BrotliUnalignedWrite64</c>).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static void BROTLI_UNALIGNED_STORE64LE(void* p, ulong v)
    {
        Unsafe.WriteUnaligned(p, BitConverter.IsLittleEndian ? v : BinaryPrimitives.ReverseEndianness(v));
    }

    /// <summary><c>BROTLI_BSR32(x)</c>: index of the highest set bit; <paramref name="x"/>
    /// must be non-zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint BROTLI_BSR32(uint x)
    {
        return (uint)BitOperations.Log2(x);
    }

    /// <summary><c>Log2FloorNonZero</c> from <c>c/enc/fast_log.h</c> — shared here because
    /// both coder lanes use it. Matches the C <c>BROTLI_BSR32((uint32_t)n)</c> path.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint Log2FloorNonZero(nuint n)
    {
        return BROTLI_BSR32((uint)n);
    }

    /// <summary><c>BROTLI_TZCNT64</c>: number of trailing zero bits; <paramref name="x"/>
    /// must be non-zero.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static uint BROTLI_TZCNT64(ulong x)
    {
        return (uint)BitOperations.TrailingZeroCount(x);
    }
}
