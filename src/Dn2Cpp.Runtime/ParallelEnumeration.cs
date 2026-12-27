using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Dn2Cpp.Runtime;

internal static class ParallelEnumeration
{
    // The native Parallel.For joins the workers and aggregates their faults.
    // Keep the enumerator alive until then, including when a worker throws.
    internal static ParallelLoopResult Run<T>(IEnumerable<T> source, ParallelOptions? options, Action<T> body)
    {
        options ??= new ParallelOptions();
        var token = options.CancellationToken;
        token.ThrowIfCancellationRequested();
        int degree = options.MaxDegreeOfParallelism;
        int workers = degree < 0 ? Environment.ProcessorCount : Math.Min(degree, Environment.ProcessorCount);
        var gate = new object();
        bool stopped = false;
        using var iterator = source.GetEnumerator();
        return Parallel.For(0, workers, options, _ =>
        {
            while (true)
            {
                T item;
                lock (gate)
                {
                    if (stopped || token.IsCancellationRequested)
                        return;
                    // No other worker may touch the enumerator after either
                    // MoveNext or Current has faulted.
                    stopped = true;
                    if (!iterator.MoveNext())
                        return;
                    item = iterator.Current;
                    stopped = false;
                }
                try
                {
                    body(item);
                }
                catch
                {
                    lock (gate) stopped = true;
                    throw;
                }
            }
        });
    }
}
