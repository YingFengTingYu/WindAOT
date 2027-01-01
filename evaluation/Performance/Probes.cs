using System.Runtime.CompilerServices;
using System.Text;

// Complement the public kernels with adverse distributions and controls.
// The probes live in their own build so the public input stays unchanged.
internal static class Probes
{
    private interface ITag { }
    private sealed class A : ITag { }
    private sealed class B { }
    private sealed class C : ITag { }
    private sealed class D { }

    internal static long Run(string name, int work) => name switch
    {
        "cast_same" => Test([new A(), new A()], work),
        "cast_alternate" => Test([new A(), new B()], work),
        "cast_cycle" => Test([new A(), new B(), new C(), new D()], work),
        "cast_mixed" => Test(Mix(1024), work),
        "cast_short" => Test(Mix(8), work),
        "alloc_small" => Allocate([64], work, 8192),
        "alloc_medium" => Allocate([1024], work, 1024),
        "alloc_large" => Allocate([4096], work, 256),
        "alloc_mixed" => Allocate([40, 96, 248, 392, 504, 736, 896, 1024, 1536, 2000, 2048, 4096], work, 960),
        "alloc_dense" => Allocate(DenseSizes(), work, 1024),
        "alloc_threads" => ConcurrentAllocation(work),
        "builder_short" => BuildText(work, false),
        "builder_format" => BuildText(work, true),
        _ => throw new ArgumentException("Unknown workload.")
    };

    private static long BuildText(int work, bool composite)
    {
        long checksum = 0;
        for (int i = 0; i < work * 100; i++)
        {
            var text = new StringBuilder(64);
            if (composite) text.AppendFormat("({0},{1}) {2}", i, i + 1, "tile");
            else text.Append('(').Append(i).Append(',').Append(i + 1).Append(") tile");
            for (int j = 0; j < text.Length; j++) checksum = unchecked(checksum * 31 + text[j]);
        }
        return checksum;
    }

    private static int[] DenseSizes()
    {
        var sizes = new int[128];
        for (int i = 0; i < sizes.Length; ++i) sizes[i] = 1 + i * 16;
        return sizes;
    }

    private static long ConcurrentAllocation(int work)
    {
        var sizes = DenseSizes();
        var totals = new long[4];
        var threads = new Thread[totals.Length];
        for (int i = 0; i < threads.Length; ++i)
        {
            int worker = i;
            threads[i] = new Thread(() => totals[worker] = Allocate(sizes, work, 256));
            threads[i].Start();
        }
        long sum = 0;
        for (int i = 0; i < threads.Length; ++i)
        {
            threads[i].Join();
            sum += totals[i];
        }
        return sum;
    }

    private static object?[] Mix(int length)
    {
        var rng = new Random(101);
        var items = new object?[length];
        for (int i = 0; i < length; i++)
            items[i] = rng.Next(5) switch
            {
                0 => new A(), 1 => new B(), 2 => new C(), 3 => new D(), _ => null
            };
        return items;
    }

    private static long Test(object?[] pattern, int work)
    {
        var items = new object?[pattern.Length == 8 ? 8 : 1024];
        for (int i = 0; i < items.Length; i++) items[i] = pattern[i % pattern.Length];
        long count = 0;
        for (int i = 0; i < work * (8192 / items.Length); i++) count += Count(items);
        return count;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Count(object?[] items)
    {
        int count = 0;
        foreach (var item in items)
            if (item is ITag) count++;
        return count;
    }

    private static long Allocate(int[] sizes, int work, int perUnit)
    {
        long checksum = 0;
        for (int i = 0; i < work * perUnit; i++)
        {
            var a = new byte[sizes[i % sizes.Length]];
            checksum += a.Length + a[i % a.Length];
            a[i % a.Length] = 1;
            GC.KeepAlive(a);
        }
        return checksum;
    }
}
