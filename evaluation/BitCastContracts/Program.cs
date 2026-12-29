using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

static class Program
{
    enum Tiny : byte { High = 0xFE }

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct Pair
    {
        internal byte First;
        internal byte Second;
    }

    struct Source { internal object? Value; }
    readonly struct Destination(object? value) { public readonly object? Value = value; }

    static void Check(bool ok, string name)
    {
        if (!ok) throw new InvalidOperationException(name);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static bool Rejected<TFrom, TTo>(TFrom value)
    {
        try
        {
            _ = Unsafe.BitCast<TFrom, TTo>(value);
            return false;
        }
        catch (NotSupportedException error)
        {
            return error.GetType() == typeof(NotSupportedException)
                && error.HResult == new NotSupportedException().HResult;
        }
    }

    static int Main()
    {
        if (!Rejected<ulong, byte>(42))
        {
            Console.WriteLine("missing size check");
            return 1;
        }
        Check(Rejected<char, int>('X') && Rejected<byte, long>(10), "widening");
        Check(Rejected<ushort, Tiny>(0xFE), "enum width");
        Console.WriteLine("unequal sizes rejected");

        Check(Rejected<object?, nint>(null) && Rejected<nint, object?>(0), "object");
        Check(Rejected<string?, string?>(null) && Rejected<byte[]?, object?>(null), "class and array");
        Console.WriteLine("reference types rejected");

        Check(Unsafe.BitCast<Tiny, sbyte>(Tiny.High) == -2, "narrow signed result");
        Check(Unsafe.BitCast<byte, Tiny>(0xFE) == Tiny.High, "enum result");
        Check(Unsafe.BitCast<int, float>(0x3f800000) == 1f, "float");
        var pair = Unsafe.BitCast<ushort, Pair>(0x1234);
        Check(pair.First == (BitConverter.IsLittleEndian ? 0x34 : 0x12) &&
              pair.Second == (BitConverter.IsLittleEndian ? 0x12 : 0x34), "byte order");
        Check(Unsafe.BitCast<Pair, ushort>(pair) == 0x1234, "packed value");
        Check(Unsafe.BitCast<nint, nuint>(-1) == nuint.MaxValue, "native unsigned");
        Check(Rejected<nint, int>(0) == (IntPtr.Size != 4), "native to int");
        Check(Rejected<nint, long>(0) == (IntPtr.Size != 8), "native to long");
        Console.WriteLine("value layouts ok");

        object marker = new object();
        var holder = Unsafe.BitCast<Source, Destination>(new Source { Value = marker });
        GC.Collect();
        Check(ReferenceEquals(holder.Value, marker), "embedded reference");
        Span<int> span = new int[] { 3, 5 };
        ReadOnlySpan<int> read = Unsafe.BitCast<Span<int>, ReadOnlySpan<int>>(span);
        span[1] = 7;
        Check(read.Length == 2 && read[1] == 7, "byref-like value");
        Console.WriteLine("managed fields ok");

        ReadOnlySpan<char> text = "AB94C";
        Check(text.IndexOfAnyInRange('0', '9') == 2 && text.IndexOfAnyExceptInRange('A', 'Z') == 2, "char range");
        // Exercise both ends of the span, including vector-sized inputs. A
        // folded pointer-width test must not change the long/ulong dispatch.
        var numbers = new nint[67];
        numbers[1] = numbers[65] = -2;
        CheckRanges<nint>(numbers, -3, -1, 0);
        var unsigned = new nuint[67];
        unsigned[1] = unsigned[65] = nuint.MaxValue;
        CheckRanges<nuint>(unsigned, nuint.MaxValue - 1, nuint.MaxValue, 0);
        var wide = new long[67];
        wide[1] = wide[65] = 1L << 40;
        CheckRanges<long>(wide, (1L << 40) - 1, (1L << 40) + 1, 0);
        var high = new ulong[67];
        high[1] = high[65] = ulong.MaxValue;
        CheckRanges<ulong>(high, ulong.MaxValue - 1, ulong.MaxValue, 0);
        Console.WriteLine("range branches ok");
        return 0;
    }

    static void CheckRanges<T>(ReadOnlySpan<T> values, T low, T high, T other) where T : IComparable<T>
    {
        Check(values.IndexOfAnyInRange(low, high) == 1, "first in range");
        Check(values.LastIndexOfAnyInRange(low, high) == 65, "last in range");
        Check(values.IndexOfAnyExceptInRange(other, other) == 1, "first outside range");
        Check(values.LastIndexOfAnyExceptInRange(other, other) == 65, "last outside range");
    }
}
