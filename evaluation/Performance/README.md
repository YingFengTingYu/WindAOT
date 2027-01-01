# Fixed-work Windows x64 comparisons

See also the [public workload driver](Public/README.md) and the
[offline Flipside replay](Flipside/README.md). Both accept a frozen input
and compare the stock CLR, SDK NativeAOT and one or more WindAOT builds.

The [12-round results and 24-order GC checks](results/win-x64/README.md)
compare the original baseline with the full set of changes. The earlier
tables below isolate intermediate builds.

The ten kernels are a local, single-threaded workload set. They use the problem
descriptions for [binary trees](https://benchmarksgame-team.pages.debian.net/benchmarksgame/description/binarytrees.html),
[N-body](https://benchmarksgame-team.pages.debian.net/benchmarksgame/description/nbody.html),
[Fannkuch](https://benchmarksgame-team.pages.debian.net/benchmarksgame/description/fannkuchredux.html),
[spectral norm](https://benchmarksgame-team.pages.debian.net/benchmarksgame/description/spectralnorm.html)
and [SciMark](https://math.nist.gov/scimark2/about.html). The LRU exercise uses
a dictionary and a linked list with 4,096 slots. The input seeds, iteration
counts, allocation patterns and outputs are defined in this directory. These
numbers apply only to these inputs. The earlier Linux experiments had a different
compiler and host and their exact managed binary was unavailable.

## Build once and compare

Run in an x64 MSVC developer PowerShell with CMake, Ninja, Python 3.10+,
.NET SDK 11.0.101, the 11.0.1 NativeAOT tools and two WindAOT tools with
the same [locked runtime pack](../../tools/Bcl/README.md).
Use a new output directory. Keep the machine on the same power plan.
Select a suitable performance core on your host. Mask 8 below selects
logical CPU 3 on the test host. Omit `--mask` for the default scheduler.

```powershell
$bench = "$PWD/evaluation/Performance"
$root = "$PWD/artifacts/measurement"
& "$bench/Build.ps1" -Out $root -Seed -Variant baseline -Tool ./artifacts/old/windaot.dll
& "$bench/Build.ps1" -Out $root -Variant candidate -Tool ./artifacts/new/windaot.dll
python -B "$bench/measure.py" $root "$root/results" baseline candidate --mask 8 --rounds 6
python -B "$bench/measure.py" $root "$root/incremental" baseline candidate --mask 8 --rounds 6 --incremental 1 --cases trees lru
```

`-Seed` publishes the reference once and freezes the PE listed in
`WindPerf.ilc.rsp`. The runner checks its SHA-256 against the stock CLR
copy and every WindAOT export. The managed input excludes CodeView paths
and the checkout revision. The native files retain release link maps
and symbols for profiling. Their hashes identify the actual builds.
The Windows reference uses NativeAOT `-O` and [x86-64-v2](https://github.com/dotnet/runtime/blob/main/docs/design/coreclr/botr/vectors-and-intrinsics.md).
The C++ side uses Unity GC, ILDiet, MSVC `/O2 /Ob2` and
[/arch:SSE4.2](https://learn.microsoft.com/en-us/cpp/build/reference/arch-x64?view=msvc-170).
CMake passes `/fp:strict` after `/fp:precise` on generated units with a
precompiled header. MSVC reports D9025 for that override. The generated
units therefore use strict semantics. No fast math, extra HotPath ISA or
skipped checks are requested. The unused curl transport is left out.

The runner sets `DN2CPP_GC_INCREMENTAL=0` unless `--incremental 1` is
specified. The generated project's CMake default is incremental. The
regular timing tables below explicitly measure stop-the-world collection.
The runner gets the two expected digests per workload from stock .NET first.
Every process runs one warm-up unit, reconstructs the inputs and measures
the specified work. The measured region includes data generation, computation
and consuming the results. Output formatting and process startup contribute
only to wall time. The comparison checks both digests including the raw floating
point bits, all LU pivots and the FFT round-trip assertion. Each kernel runs
in a fresh process, with no simultaneous measurements. The runner rotates the
workload order and for three engines uses each of the six orders once per six
rounds. It records elapsed ticks and frequency, wall time, allocation requests
on the current thread and the change in `GC.CollectionCount(0)`. GC counters
and object sizes have different definitions across collectors. Compare those
counters within the same runtime.

## Check saved timings

Run `python -B evaluation/Performance/verify.py` from the repository root.
It reads the saved CSV and JSON pairs, checks engine order, sample counts,
work, answers and tick conversions, and recomputes the medians. A group
of receipts must agree on the managed input, CoreLib, NativeAOT executable,
affinity and compiler options. Each variant label must identify one build.
The checker also accepts one or more paths to fresh `summary.json` files.
It checks internal consistency. Rebuild and rerun the inputs to independently
verify the binaries and outputs.

For the four-engine test, add a third WindAOT build and run
`measure.py` with the three variant names and `--cases trees lru --rounds 24`.
Use `--incremental 1` in a separate output directory to exercise dirty tracking.

## Sample separately

Install the Visual Studio Diagnostics Hub CPU Usage collector and Windows
Performance Toolkit. Use a developer shell with `xperf.exe` available or
supply its path with `-Xperf`.

```powershell
foreach ($case in 'trees','sparse','fft','sor','lu') {
    & "$bench/Profile.ps1" -VariantDir "$root/baseline" -Case $case -Mask 8
}
```

The [VS collector](https://learn.microsoft.com/en-us/visualstudio/profiling/profile-apps-from-command-line)
attaches to the launched child for a longer run. ETW may contain other
process metadata. The reducer filters the dumper stream by image and PID,
rebases instruction addresses with the matching MSVC map and removes the
temporary ETL after processing. Counts are sampled instruction pointers.
Nearby instructions can receive attribution and identical COMDATs can share
a symbol address. Check disassembly and measure a local change in isolation
before drawing conclusions. No profiling runs enter the timing table.

## Initial Windows evidence

[Reference receipts](results/win-x64/pre.json), [all 100 timings](results/win-x64/pre.csv)
and [five sample histograms](results/win-x64/baseline-profiles.json) come
from ddec7582 on a Core Ultra 7 258V, Windows 11 build 26300, MSVC 19.52.37032,
CMake 4.3.1, mask 8, non-incremental Unity GC. All five two-way
rounds matched stock .NET 11.0.1. Rebuilding the frozen input in an independent
directory containing a space produced the same SHA-256.

| Kernel | NativeAOT median ms | WindAOT median ms |
| --- | ---: | ---: |
| N-body | 407.94 | 444.68 |
| Binary trees | 373.95 | 592.44 |
| Fannkuch | 427.25 | 454.17 |
| Spectral norm | 555.67 | 555.78 |
| LRU | 565.64 | 507.81 |
| FFT | 434.42 | 420.65 |
| SOR | 476.28 | 510.90 |
| Monte Carlo | 545.71 | 449.72 |
| Sparse | 381.09 | 627.32 |
| LU | 422.51 | 522.74 |

Of 6,473 tree samples, 1,620 fell in `GC_malloc`, 1,152 in `GC_mark_from`
and 612 in `GC_build_fl`. The initial binary called the out-of-line write
barrier even with dirty tracking off. For sparse multiplication 4,820 of
4,834 samples were in the kernel. Its inner loop contained separate lower
and upper checks for data-dependent indexes. The FFT, SOR and LU samples
were concentrated in their transform, relaxation and decomposition loops.

## Paired Windows rerun

The baseline tool was built at `ddec7582` and the candidate at `e10df23d`.
Both use the same frozen IL, CoreLib, compiler flags and CPU affinity as
above. The NativeAOT executable also has the same hash as the initial run.
The [receipt](results/win-x64/post.json) and [180 timed runs](results/win-x64/post.csv)
record six fresh rounds on the same machine. All warm-up and full-work
answers matched the .NET 11.0.1 reference, including floating-point bits.
All timings are included, even the slower outliers.

Each time column gives the median in milliseconds. Change compares the two
WindAOT medians. Paired change takes the median of the six within-round
time ratios. Negative values indicate less time for the same work.

| Kernel | NativeAOT | Baseline | Candidate | Change | Paired change |
| --- | ---: | ---: | ---: | ---: | ---: |
| N-body | 419.27 | 455.99 | 460.65 | +1.02% | +0.18% |
| Binary trees | 397.00 | 604.39 | 575.74 | -4.74% | -5.17% |
| Fannkuch | 440.21 | 457.70 | 455.82 | -0.41% | +0.03% |
| Spectral norm | 568.85 | 563.59 | 569.30 | +1.01% | +1.07% |
| LRU | 587.69 | 521.15 | 474.03 | -9.04% | -9.74% |
| FFT | 438.86 | 429.58 | 432.74 | +0.74% | +0.60% |
| SOR | 475.27 | 510.20 | 515.48 | +1.03% | -0.22% |
| Monte Carlo | 554.17 | 452.82 | 450.25 | -0.57% | -0.15% |
| Sparse | 389.53 | 643.90 | 621.47 | -3.48% | -3.17% |
| LU | 437.01 | 543.65 | 540.70 | -0.54% | -0.44% |

With each kernel weighted equally, the geometric mean of WindAOT time
divided by NativeAOT time moved from 1.103 to 1.086. The geometric mean
of candidate time divided by baseline time was 0.985. These are Windows
observations for this workload set only. In particular, FFT, SOR and LU
show no clear change beyond run-to-run variation.

The separate [incremental comparison](results/win-x64/incremental.json)
has [36 timings](results/win-x64/incremental.csv). Binary trees changed
from 661.64 to 645.91 ms and LRU from 600.86 to 572.83 ms. Their paired
changes were -2.52% and -2.38%. The earlier run isolating just the store
guard at `a0536df0` found paired changes of -5.28% and -10.17% with
[stop-the-world GC](results/win-x64/barrier_default.json)
([timings](results/win-x64/barrier_default.csv)) and -0.61% and +1.04% with
[incremental GC](results/win-x64/barrier_incremental.json)
([timings](results/win-x64/barrier_incremental.csv)). An incremental speedup
from this guard alone is uncertain. Dirty tracking remains active whenever
the collector requires it.

The [five new CPU profiles](results/win-x64/candidate-profiles.json) were
collected separately. In 5,913 tree samples, 1,314 landed in `GC_malloc`,
1,119 in `GC_mark_from` and 650 in `GC_build_fl`. Allocation and tracing
remain substantial. For sparse multiplication, 4,549 of 4,563 samples
were in the kernel. The MSVC disassembly now has one unsigned compare
and branch for a column subscript loaded from another array. Both signed
loop tests and null checks remain. Applying unsigned checks to every index
in an earlier trial duplicated loop guards. Assuming lengths at allocation
sites failed to yield a repeatable improvement. Neither experiment shipped.

The FFT and SOR hot instruction sequences matched after ignoring link
addresses. LU had the same instruction count with some register changes.
No floating-point flags were relaxed. The
[array and GC checks](../ArrayGcChecks/README.md) cover bounds, exception
ordering, native-sized lengths, covariance and live references. The 91
checks at this stage passed on stock .NET and in both collector modes on Windows x86 and
x64 with Unity GC, plus x64 with upstream GC 8.2.8 and ILDiet disabled.
