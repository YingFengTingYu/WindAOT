using System.Globalization;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Dn2Cpp.Evaluation;

internal static class Program
{
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct Packet
    {
        public byte Tag;
        public uint Score;
        public short Delta;
        public nint Peer;
    }

    [StructLayout(LayoutKind.Explicit, Size = 4)]
    private struct Overlay
    {
        [FieldOffset(0)] public uint Word;
        [FieldOffset(0)] public byte First;
    }

    private sealed class Cell<T>(T value, Cell<T>? previous)
    {
        public T Value = value;
        public readonly Cell<T>? Previous = previous;
    }

    private interface IAdjust<T> { T Run(T x); }
    private struct Adjust(int bias) : IAdjust<int>
    {
        public int Run(int x) => x * 3 + bias;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Generic<T>(T op, int x) where T : IAdjust<int> => op.Run(x);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref int Interior() => ref new Cell<int>(7331, null).Value;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Collect()
    {
        ref int retained = ref Interior();
        var start = new Cell<string>("retained", null);
        Cell<int>? head = null;
        for (int i = 1; i <= 4096; ++i)
        {
            head = new Cell<int>(i, head);
            if ((i & 1023) == 0) GC.Collect();
        }
        int sum = 0;
        for (; head is not null; head = head.Previous) sum += head.Value;
        GC.Collect();
        return sum + retained + start.Value.Length;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static uint Motion()
    {
        long x = -28473, y = 2L << 16, vx = 1901, vy = -413;
        uint hash = 2166136261;
        for (int tick = 0; tick < 8192; ++tick)
        {
            vx += (tick * 73 % 23) - 11;
            vy += 29;
            x += vx;
            y += vy;
            if (y > 15L << 16) { y = (30L << 16) - y; vy = (-vy * 243) >> 8; }
            if (x > 20L << 16 || x < -(20L << 16)) vx = -vx;
            hash = unchecked((hash ^ (uint)x ^ ((uint)y << 7) ^ (uint)vy) * 16777619);
        }
        return hash;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Wide(ulong x, ulong y)
    {
        Console.WriteLine(BitOperations.LeadingZeroCount(x));
        Console.WriteLine(BitOperations.TrailingZeroCount(y));
        Console.WriteLine(Math.BigMul(x, y, out ulong lo));
        Console.WriteLine(lo);
        Console.WriteLine(Math.BigMul(-(long)x, (long)y, out long signedLow));
        Console.WriteLine(signedLow);
        long atom = 0;
        Volatile.Write(ref atom, (long)y);
        Console.WriteLine(Interlocked.Add(ref atom, (long)x));
        Console.WriteLine(Volatile.Read(ref atom));
    }

    private static unsafe void Main()
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        Console.WriteLine("layout");
        Packet packet = new() { Tag = 13, Score = 0x11223344, Delta = -53, Peer = 17 };
        Console.WriteLine(IntPtr.Size);
        Console.WriteLine(sizeof(Packet));
        Console.WriteLine((int)((byte*)&packet.Peer - (byte*)&packet));
        Console.WriteLine(*(byte*)&packet.Score);
        Console.WriteLine(new Overlay { Word = 0x12345678 }.First);
        Console.WriteLine(BitConverter.IsLittleEndian);
        Console.WriteLine("rva");
        int[] data = [0x1020304, -32769, 13, 77443, -9, 0x12345678, 88];
        int sum = 0;
        foreach (int value in data) sum = unchecked(sum * 31 + value);
        Console.WriteLine(sum);
        ReadOnlySpan<ushort> words = [0x3412, 0xabc1, 0x1234, 0xff00, 0x4142, 0x0066];
        Console.WriteLine((int)words[packet.Peer % words.Length == 5 ? 1 : 2]);
        Console.WriteLine("generic");
        Console.WriteLine(Generic(new Adjust(9), 11));
        Console.WriteLine("collect");
        Console.WriteLine(Collect());
        Console.WriteLine("motion");
        Console.WriteLine(Motion());
        Console.WriteLine("wide");
        Wide(0x0000001234567890, 0x5234800000000000);
        Console.WriteLine("end");
    }
}
