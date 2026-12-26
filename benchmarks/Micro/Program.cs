using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;

// Keep this file standalone. Older framework profiles can define NO_INT128.
public static class Program
{
    public static int Main(string[] args)
    {
        int warmup, samples, work;
        if (args.Length != 4 || !int.TryParse(args[1], out warmup) ||
            !int.TryParse(args[2], out samples) || !int.TryParse(args[3], out work) ||
            warmup < 0 || warmup > 1000000 || samples < 1 || samples > 1000000 || work < 1)
            return 2;

        int kind;
#if !NO_INT128
        if (args[0] == "fixed") kind = 0;
        else
#endif
        if (args[0] == "dispatch") kind = 1;
        else if (args[0] == "alloc") kind = 2;
        else if (args[0] == "live") kind = 3;
        else return 2;

        long[] elapsed = new long[samples];
        uint checksum = 0;
        for (int i = -warmup; i < samples; ++i)
        {
            long start = Stopwatch.GetTimestamp();
            uint result = Run(kind, work);
            long ticks = Stopwatch.GetTimestamp() - start;
            if (i != -warmup && result != checksum) return 3;
            checksum = result;
            if (i >= 0) elapsed[i] = ticks;
        }

        Console.Write("WAB1 ");
        Console.Write(args[0]);
        Write(warmup);
        Write(samples);
        Write(work);
        Write(checksum);
        Write(Stopwatch.Frequency);
        for (int i = 0; i < samples; ++i) Write(elapsed[i]);
        Console.WriteLine();
        return 0;
    }

    private static void Write(long number)
    {
        Console.Write(" ");
        Console.Write(number);
    }

    private static uint Run(int kind, int work)
    {
#if !NO_INT128
        if (kind == 0) return Fixed(work);
#endif
        if (kind == 1) return Dispatch(work);
        if (kind == 2) return Allocate(work);
        return Live(work);
    }

#if !NO_INT128
    // Signed Q76.52 recurrence with a varying, nonzero divisor. Intermediate
    // products exceed a machine word, but remain well within signed Int128.
    private static uint Fixed(int count)
    {
        const long unit = 1L << 52;
        Int128 x = unit / 3;
        uint digest = 37;
        for (int i = 0; i < count; ++i)
        {
            Int128 scale = unit - ((long)(i & 255) << 41);
            Int128 delta = ((long)(digest & 511) - 256) << 40;
            Int128 next = ((x * scale) >> 52) + delta;
            x = (next << 52) / (2 * unit - scale + (unit >> 4));
            digest = unchecked(digest * 16777619u ^ (uint)x ^ (uint)(x >> 32));
        }
        return digest;
    }
#endif

    private abstract class Step { public abstract uint Apply(uint value); }
    private sealed class Add : Step
    {
        public override uint Apply(uint value) { return unchecked(value + 1013904223u); }
    }
    private sealed class Multiply : Step
    {
        public override uint Apply(uint value) { return unchecked(value * 1664525u); }
    }
    private sealed class Rotate : Step
    {
        public override uint Apply(uint value) { return (value << 11) | (value >> 21); }
    }
    private sealed class Flip : Step
    {
        public override uint Apply(uint value) { return value ^ 0x9e3779b9u; }
    }

    private static uint Dispatch(int count)
    {
        Step[] steps = { new Add(), new Multiply(), new Rotate(), new Flip() };
        uint digest = 37;
        for (int i = 0; i < count; ++i)
            digest = steps[((digest >> 24) + (uint)i) & 3].Apply(digest);
        return digest;
    }

    private sealed class Cell
    {
        public uint Value;
        public Cell(uint value) { Value = value; }
    }

    private static uint Fold(Cell[] cells)
    {
        uint digest = 37;
        for (int i = 0; i < cells.Length; ++i)
            digest = unchecked(digest * 16777619u ^ cells[i].Value);
        return digest;
    }

    private static uint Allocate(int count)
    {
        // Retain up to 64 cells and consume each one, including the tail.
        Cell[] ring = new Cell[count < 64 ? count : 64];
        uint digest = 37;
        for (int i = 0; i < count; ++i)
        {
            int slot = i & 63;
            if (i >= 64) digest = unchecked(digest * 16777619u ^ ring[slot].Value);
            ring[slot] = new Cell(digest ^ (uint)i);
        }
        return digest ^ Fold(ring);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static ref uint Interior(uint value)
    {
        return ref new Cell(value).Value;
    }

    private static uint Live(int count)
    {
        Cell[] survivors = new Cell[count];
        for (int i = 0; i < count; ++i) survivors[i] = new Cell((uint)i);
        // The extra owner has no explicit reference except this field byref.
        ref uint field = ref Interior((uint)count ^ 0xbadc0deu);
        GC.Collect();
        uint digest = Allocate(128);
        field ^= digest;
        return Fold(survivors) ^ field;
    }
}
