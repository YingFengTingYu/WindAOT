# Fixed-work Windows x64 comparisons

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
CMake 4.3.1, mask 8, default non-incremental Unity GC. All five two-way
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
