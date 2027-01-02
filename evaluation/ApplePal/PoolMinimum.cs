using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

internal static partial class Program
{
    private delegate void ReadMinimum(out int workers, out int completion);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct PackedCounts
    {
        public byte Head;
        public int Workers;
        public int Completion;
        public byte Tail;
    }

    // xUnit reaches both overloads through GetRuntimeMethod and expects
    // MethodInfo.Invoke to write the two byrefs back into the object array.
    private static void PoolMinimum()
    {
        int before = ThreadPool.ThreadCount;
        ThreadPool.GetMinThreads(out int workers, out int completion);
        bool native = !RuntimeFeature.IsDynamicCodeSupported;
        Check(workers > 0 && completion > 0, "positive thread pool minima");
        if (native)
            Check(workers <= Environment.ProcessorCount && completion == 1 && ThreadPool.ThreadCount == before,
                "fixed minimum without starting the pool");

        var pool = Type.GetType("System.Threading.ThreadPool", throwOnError: true)!;
        var get = pool.GetRuntimeMethod("GetMinThreads", [typeof(int).MakeByRefType(), typeof(int).MakeByRefType()])!;
        var set = pool.GetRuntimeMethod("SetMinThreads", [typeof(int), typeof(int)])!;
        object?[] values = [0, 0];
        Check(get.Invoke(null, values) == null && (int)values[0]! == workers && (int)values[1]! == completion,
            "minimum worker and completion writeback");
        Check((bool)set.Invoke(null, values)! && ThreadPool.SetMinThreads(workers, completion), "unchanged minima");
        if (native)
            Check(!(bool)set.Invoke(null, [workers + 1, completion])! &&
                !ThreadPool.SetMinThreads(workers, completion + 1) && !ThreadPool.SetMinThreads(-1, -1),
                "fixed pool accepted a change");
        ThreadPool.GetMinThreads(out int alias, out alias);
        Check(alias == completion, "overlapping output order");
        var fields = new PackedCounts { Head = 7, Tail = 11 };
        ReadMinimum read = ThreadPool.GetMinThreads;
        read(out fields.Workers, out fields.Completion);
        Check(fields.Head == 7 && fields.Tail == 11 && fields.Workers == workers && fields.Completion == completion,
            "packed thread pool counters");

        var query = Task.Run(() =>
        {
            ThreadPool.GetMinThreads(out int actual, out int io);
            return actual == workers && io == completion;
        });
        Check(query.Wait(10000) && query.Result, "worker observed different minima");
        Console.WriteLine($"PASS ThreadPool minimum reflection workers={workers} io={completion}");
    }
}
