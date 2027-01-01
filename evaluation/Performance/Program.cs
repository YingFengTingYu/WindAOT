using System.Diagnostics;
using System.Runtime.CompilerServices;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Run(string name, int work) => name switch
    {
        "trees" => General.Trees(work),
        "nbody" => General.Orbit(work),
        "fannkuch" => General.Flips(work),
        "spectral" => General.Spectral(work),
        "lru" => General.Cache(work),
        "fft" => Numeric.Fft(work),
        "sor" => Numeric.Relax(work),
        "monte" => Numeric.Integrate(work),
        "sparse" => Numeric.Sparse(work),
        "lu" => Numeric.Factor(work),
#if PUBLIC_INPUTS
        _ => PublicWork.Run(name, work)
#elif PERF_PROBES
        _ => Probes.Run(name, work)
#elif MOLE_SIMULATION
        _ => SimulationWork.Run(name, work)
#elif PERF_RESOURCES
        _ => ResourceWork.Run(name, work)
#else
        _ => throw new ArgumentException("Unknown workload.")
#endif
    };

    private static int Main(string[] args)
    {
        if (args.Length != 2 || !int.TryParse(args[1], out int work) || work is < 1 or > 10000)
            return 2;
        var name = args[0];
        long frequency = Stopwatch.Frequency;
        _ = Stopwatch.GetTimestamp();
        // Keep a fixed one-unit prelude outside the measurement. Each timed
        // invocation constructs its own inputs and consumes its full output.
        long warm = Run(name, 1);
        int before = GC.CollectionCount(0);
        long bytes = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        long answer = Run(name, work);
        long elapsed = Stopwatch.GetTimestamp() - start;
        bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
        int collections = GC.CollectionCount(0) - before;
        Console.WriteLine($"PERF {name} {work} {warm} {answer} {elapsed} {frequency} {bytes} {collections}");
        return elapsed > 0 && frequency > 0 && bytes >= 0 && collections >= 0 ? 0 : 1;
    }
}

internal struct Digest
{
    public long Value;
    public void Add(long element) => Value = unchecked(Value * 1000003 + element);
    public void Add(double element) => Add(BitConverter.DoubleToInt64Bits(element));
    public void Add(double[] row)
    {
        for (int i = 0; i < row.Length; ++i) Add(row[i]);
    }
}
