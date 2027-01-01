using BenchmarkDotNet.Samples;
using GuardedDevirtualization;
using PerfLabTests;
using System.Threading.Tests;

internal static class PublicWork
{
    internal static long Run(string name, int work)
    {
        long result = 0;
        switch (name)
        {
            case "binarytrees":
                var trees = new BenchmarksGame.BinaryTrees_2();
                for (int i = 0; i < work; i++) result += trees.RunBench();
                break;
            case "matmult":
                return Multiply(work);
            case "addarray":
                var add = new Benchstone.BenchI.AddArray();
                for (int i = 0; i < work; i++) if (add.Test()) result++;
                break;
            case "newarray":
                var arrays = new System.Tests.Perf_GC<byte>();
                for (int i = 0; i < work * 100; i++)
                {
                    var a = arrays.NewOperator_Array(1000);
                    result += a.Length + a[i % a.Length];
                    GC.KeepAlive(a);
                }
                break;
            case "interface":
                var iface = new TwoClassInterface();
                var input = new TwoClassInterface.TestInput(0.5);
                for (int i = 0; i < work * 10; i++) result += iface.Call(input);
                break;
            case "virtual":
                var virt = new TwoClassVirtual();
                var receivers = new TwoClassVirtual.TestInput(0.5);
                for (int i = 0; i < work * 10; i++) result += virt.Call(receivers);
                break;
            case "delegate":
                var invoke = new DelegatePerf();
                invoke.SetupDelegateInvoke();
                for (int i = 0; i < work; i++) result += invoke.DelegateInvoke();
                break;
            case "isinst":
                var cast = new CastingPerf();
                cast.SetupCheckObjIsInterfaceYes();
                cast.SetupCheckObjIsInterfaceNo();
                for (int i = 0; i < work; i++)
                {
                    if (cast.CheckObjIsInterfaceYes()) result++;
                    if (cast.CheckObjIsInterfaceNo()) result += 2;
                }
                break;
            case "covariance":
                var cov = new CastingPerf();
                cov.SetupCheckArrayIsInterfaceYes();
                cov.SetupCheckArrayIsInterfaceNo();
                for (int i = 0; i < work; i++)
                {
                    if (cov.CheckArrayIsInterfaceYes()) result++;
                    if (cov.CheckArrayIsInterfaceNo()) result += 2;
                }
                break;
            case "monitor":
                var sync = new Perf_Monitor();
                for (int i = 0; i < work * 1000; i++) sync.EnterExit();
                return work * 1000;
            case "interlocked":
                var atomic = new Perf_Interlocked();
                for (int i = 0; i < work * 10000; i++) result += atomic.Increment_int();
                break;
            case "append":
                var strings = new IntroSmokeStringBuilder();
                for (int i = 0; i < work; i++)
                {
                    var b = strings.Append_Strings(1000);
                    result += b.Length + b[b.Length - 1];
                }
                break;
            case "indexof":
                var search = new IntroArrayParam();
                int[] data = Enumerable.Range(0, 100).ToArray();
                for (int i = 0; i < work * 1000; i++) result += search.ArrayIndexOf(data, 101);
                break;
            default:
                throw new ArgumentException("Unknown workload.");
        }
        return result;
    }

    // Drive the upstream sparse kernel directly so that all output bits can
    // be checked. Use five nonzeros per row, as in the small SciMark case.
    private static long Multiply(int work)
    {
        const int n = 1000;
        double[] x = new double[n], y = new double[n], val = new double[5 * n];
        int[] row = new int[n + 1], col = new int[5 * n];
        var rng = new Random(101010);
        for (int r = 0; r < n; r++)
        {
            x[r] = rng.NextDouble();
            row[r + 1] = row[r] + 5;
            for (int j = 0; j < 5; j++)
            {
                col[row[r] + j] = j * Math.Max(1, r / 5);
                val[row[r] + j] = rng.NextDouble();
            }
        }
        SciMark2.SparseCompRow.matmult(y, val, row, col, x, work * 100);
        Digest digest = default;
        digest.Add(y);
        return digest.Value;
    }
}
