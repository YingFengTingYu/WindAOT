using System.Runtime.CompilerServices;

internal static class Program
{
    private static int checks;
    private static int effects;

    private static void Check(bool result)
    {
        if (!result) throw new InvalidOperationException($"Check {checks + 1} failed");
        checks++;
    }

    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { checks++; return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name} at check {checks + 1}");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Bump(ref long slot) => ++slot;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Replace(ref object slot) => slot = "changed";

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Effect(int value)
    {
        effects++;
        return value;
    }

    private static void Indexes()
    {
        int[] keys = [0, 2, -1, 3, int.MinValue, int.MaxValue];
        int[] small = [3, 4, 5];
        long[] wide = [11, 12, 13];
        double[] real = [3.5, 4.25, -7.125];
        byte[] narrow = [0, 127, 255];
        string[] words = ["a", "b", "c"];
        object[] covariant = words;
        for (int i = 0; i < 2; i++)
        {
            int j = keys[i];
            Check(small[keys[i]] == j + 3);
            Check(real[keys[i]] == (i == 0 ? 3.5 : -7.125));
            Check(narrow[keys[i]] == i * 255);
            Check(ReferenceEquals(words[j], covariant[keys[i]]));
            Bump(ref wide[keys[i]]);
            small[keys[i]] *= 2;
            covariant[keys[i]] = "ok";
        }
        Check(wide[0] == 12 && wide[1] == 12 && wide[2] == 14 && small[0] == 6 && small[2] == 10);
        Check(words[0] == "ok" && words[1] == "b" && words[2] == "ok");
        Throws<ArrayTypeMismatchException>(() => covariant[keys[1]] = new object());
        for (int i = 2; i < keys.Length; i++)
        {
            int p = i;
            Throws<IndexOutOfRangeException>(() => _ = small[keys[p]]);
            Throws<IndexOutOfRangeException>(() => small[keys[p]] = 7);
            Throws<IndexOutOfRangeException>(() => _ = real[keys[p]]);
            Throws<IndexOutOfRangeException>(() => real[keys[p]] = -1);
            Throws<IndexOutOfRangeException>(() => _ = narrow[keys[p]]);
            Throws<IndexOutOfRangeException>(() => Bump(ref wide[keys[p]]));
            Throws<IndexOutOfRangeException>(() => _ = covariant[keys[p]]);
            Throws<IndexOutOfRangeException>(() => covariant[keys[p]] = "outside");
        }
        int[]? missing = null;
        double[]? absent = null;
        Throws<NullReferenceException>(() => _ = missing![keys[2]]);
        Throws<NullReferenceException>(() => absent![keys[4]] = Effect(88));
        Check(effects == 1);
        Throws<IndexOutOfRangeException>(() => _ = absent![keys[Effect(keys.Length)]]);
        Check(effects == 2);
        Throws<IndexOutOfRangeException>(() => _ = Array.Empty<int>()[keys[0]]);
        Check(small[0] == 6 && words[1] == "b" && real[2] == -7.125);

        short[] offsets = [-1, 0, 1, 3];
        uint[] unsigned = [1u, uint.MaxValue];
        small[offsets[2]] = 35;
        real[unsigned[0]] = 21.5;
        Check(small[unsigned[0]] == 35 && real[offsets[2]] == 21.5);
        Throws<IndexOutOfRangeException>(() => _ = small[offsets[0]]);
        Throws<IndexOutOfRangeException>(() => small[offsets[3]]++);
        Throws<IndexOutOfRangeException>(() => real[unsigned[1]] = 123);
        Throws<IndexOutOfRangeException>(() => Replace(ref covariant[keys[2]]));
        Throws<ArrayTypeMismatchException>(() => Replace(ref covariant[keys[1]]));
        object[] exact = ["waiting"];
        Replace(ref exact[keys[0]]);
        Check((string)exact[0] == "changed" && words[2] == "ok");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T Read<T>(T[] items, nint index) => items[index];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static T[] Allocate<T>(nint length) => new T[length];

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void NativeIndex(nint bad)
    {
        int[] ints = [17, 18];
        byte[] bytes = [21, 22];
        long[] longs = [31, 32];
        object[] objects = new string[] { "first", "last" };
        Slot[] slots = new Slot[2];
        int[]? missing = null;

        Throws<IndexOutOfRangeException>(() => _ = ints[bad]);
        Throws<IndexOutOfRangeException>(() => ints[bad] = 9);
        Throws<IndexOutOfRangeException>(() => _ = bytes[bad]);
        Throws<IndexOutOfRangeException>(() => bytes[bad] = 8);
        Throws<IndexOutOfRangeException>(() => Bump(ref longs[bad]));
        Throws<IndexOutOfRangeException>(() => _ = objects[bad]);
        Throws<IndexOutOfRangeException>(() => objects[bad] = new object());
        Throws<IndexOutOfRangeException>(() => _ = Read(slots, bad));
        Throws<IndexOutOfRangeException>(() => slots[bad] = default);
        Throws<NullReferenceException>(() => _ = missing![bad]);
        Throws<OverflowException>(() => _ = new int[bad]);
        Throws<OverflowException>(() => _ = Allocate<string>(bad));
        Throws<OverflowException>(() => _ = Allocate<double>(bad));
        Check(ints[1] == 18 && bytes[1] == 22 && longs[1] == 32 && (string)objects[1] == "last");
    }

    private static void NativeOperands()
    {
        nint one = Effect(1);
        var a = Allocate<uint>(one + 1);
        a[one] = uint.MaxValue;
        Check(Read(a, one) == uint.MaxValue && a.Length == 2 && effects == 3);
        Check(Allocate<object>(one - 1).Length == 0);
        // Both 64-bit operands would alias the last slot after truncation.
        NativeIndex(IntPtr.Size == 8 ? unchecked((nint)4294967297L) : -1);
        NativeIndex(IntPtr.Size == 8 ? unchecked((nint)(-4294967295L)) : -2);
    }

    private sealed class Link(int id, Link? previous)
    {
        public readonly int Id = id;
        public readonly Link? Previous = previous;
    }
    private struct Slot { public Link? Item; }
    private sealed class Root
    {
        public Link? Head;
        public readonly Link?[] Entries = new Link?[2048];
        public readonly Slot[] Slots = new Slot[2048];
    }
    private static readonly Root Kept = new();
    private static long requested;
    private static Link? pressure;

    private static void SmallAllocations()
    {
        // Exercise both sides of every tiny-list cutoff on x86 and x64.
        // Leave one set alive while we dirty, drop and refill the rest.
        var bytes = new byte[513][];
        var refs = new Link?[129][];
        for (int pass = 0; pass < 96; ++pass)
        {
            for (int i = 0; i < bytes.Length; ++i)
            {
                byte[] data = new byte[i];
                if (i != 0)
                {
                    if (data[0] != 0 || data[i - 1] != 0)
                        throw new InvalidOperationException("Uncleared byte array");
                    data[0] = (byte)pass;
                    data[i - 1] = (byte)i;
                }
                if (pass == 0 || (i & 1) == 0) bytes[i] = data;
            }
            for (int i = 0; i < refs.Length; ++i)
            {
                var data = new Link?[i];
                if (i != 0)
                {
                    if (data[0] != null || data[i - 1] != null)
                        throw new InvalidOperationException("Uncleared reference array");
                    data[i - 1] = new Link(pass * 1000 + i, null);
                }
                if (pass == 0 || (i & 1) == 0) refs[i] = data;
            }
            if ((pass & 15) == 15) GC.Collect();
        }
        for (int i = 0; i < bytes.Length; ++i)
        {
            int pass = (i & 1) == 0 ? 95 : 0;
            if (bytes[i].Length != i || (i > 0 && bytes[i][i - 1] != (byte)i)
                || (i > 1 && bytes[i][0] != pass))
                throw new InvalidOperationException("Corrupt byte array");
        }
        for (int i = 0; i < refs.Length; ++i)
        {
            int pass = (i & 1) == 0 ? 95 : 0;
            if (refs[i].Length != i || (i > 0 && refs[i][i - 1]!.Id != pass * 1000 + i))
                throw new InvalidOperationException("Corrupt reference array");
        }
        Check(bytes[0].Length == 0 && refs[0].Length == 0);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Populate()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        Link? head = null;
        for (int i = 0; i < 65536; ++i)
        {
            head = new Link(i, head);
            if (i % 32 == 0) Kept.Entries[i / 32] = new Link(-1 - i, null);
            if (i % 32 == 1) Kept.Slots[i / 32].Item = new Link(i + 100000, null);
        }
        Kept.Head = head;
        requested = GC.GetAllocatedBytesForCurrentThread() - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Churn()
    {
        for (int i = 0; i < 1024 * 1024; i++)
            pressure = new Link(i, (i & 127) == 0 ? null : pressure);
    }

    private static void Retention()
    {
        // Age the containers first. The allocating thread exits before the
        // churn so its stack cannot be the remaining root of the young links.
        Check(Kept.Head == null && Kept.Entries[0] == null && Kept.Slots[0].Item == null);
        GC.Collect();
        var worker = new Thread(Populate);
        worker.Start();
        worker.Join();
        Check(requested >= 65536L * IntPtr.Size);
        Churn();
        GC.Collect();
        int expected = 65536;
        for (var p = Kept.Head; p != null; p = p.Previous)
            if (p.Id != --expected) throw new InvalidOperationException("Broken heap link");
        Check(expected == 0 && pressure!.Id == 1024 * 1024 - 1);
        for (int i = 0; i < Kept.Entries.Length; i++)
        {
            if (Kept.Entries[i]!.Id != -1 - 32 * i || Kept.Slots[i].Item!.Id != 100001 + 32 * i)
                throw new InvalidOperationException("Missing stored reference");
        }
        Check(Kept.Head!.Id == 65535);
    }

    private static void Main()
    {
        Indexes();
        NativeOperands();
        SmallAllocations();
        Retention();
        Console.WriteLine($"PASS {checks} checks, 65536 links, 4096 stored references, {requested} requested bytes");
    }
}
