# Windows x64 allocation and bounds results

The [method and build commands](../../README.md) apply to this comparison.
The baseline is `ddec7582`. Build `22d2aefa` includes the GC store guard,
native-width array validation, indirect subscript checks and the Unity
allocator change. All 360 samples in [final.csv](final.csv) used the same
managed input and verified both answers against stock .NET 11.0.1. The
[receipt](final.json) records executable hashes, CoreLib, ISA, compiler
flags and CPU mask. The host is the same Core Ultra 7 258V on Windows 11
build 26300. All six engine orders ran twice per workload.

Each time column reports the median of 12 rounds in milliseconds. Change
divides the new median by the old median and subtracts one. Paired change
takes that ratio within each round before calculating the median.
Negative changes mean less time. All samples are retained.

| Kernel | NativeAOT | Baseline | 22d2aefa | Change | Paired change |
| --- | ---: | ---: | ---: | ---: | ---: |
| N-body | 413.57 | 448.19 | 449.51 | +0.30% | -0.33% |
| Binary trees | 386.35 | 591.36 | 546.15 | -7.64% | -7.06% |
| Fannkuch | 430.56 | 448.84 | 447.26 | -0.35% | +0.08% |
| Spectral norm | 562.06 | 555.20 | 555.08 | -0.02% | -0.19% |
| LRU | 574.01 | 518.24 | 468.87 | -9.52% | -9.41% |
| FFT | 435.37 | 427.21 | 424.46 | -0.64% | -0.20% |
| SOR | 468.19 | 506.01 | 503.58 | -0.48% | -0.07% |
| Monte Carlo | 544.12 | 447.30 | 447.71 | +0.09% | -0.40% |
| Sparse | 380.53 | 626.72 | 607.29 | -3.10% | -3.48% |
| LU | 427.72 | 528.24 | 529.91 | +0.32% | +1.66% |

The equal-weight geometric mean of WindAOT time divided by NativeAOT time
moved from 1.106 to 1.082. The geometric mean of the ten new-to-old
time ratios was 0.9783, a 2.17% reduction. The clearest repeatable reductions were in
trees, LRU and sparse. Sparse and trees still took 1.60 and 1.41 times the
NativeAOT time. FFT, SOR and LU showed no convincing improvement. These
figures apply to the Windows workloads here. The separate Linux baseline
uses different tools and its exact IL was unavailable.

## Separating the GC changes

The benchmark runner sets `DN2CPP_GC_INCREMENTAL=0` for the table above.
Generated builds enable incremental collection by default. We tested that
mode separately. The [first six rounds](final_incremental.json)
([samples](final_incremental.csv)) showed a possible regression. Trees went
from 639.33 to 724.09 ms (+13.26%), while LRU went from 571.02 to 581.71 ms
(+1.87%). An [isolated six-round comparison](limit.json)
([samples](limit.csv)) with incremental collection off showed 546.20 to
552.20 ms for trees and 462.59 to 463.95 ms for LRU when adding only the
allocator change.

To check these signals, we included NativeAOT and all three WindAOT
executables in the same run. Each of the 24 orders occurred exactly once
per workload per GC mode. The intermediate build at `e10df23d` already
includes the reference store guard and array changes. Each time is a median
in milliseconds. Paired change compares the last two WindAOT builds.

| Mode | Kernel | NativeAOT | ddec7582 | e10df23d | 22d2aefa | Paired change |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Incremental | Binary trees | 410.74 | 651.59 | 654.05 | 633.35 | -4.46% |
| Incremental | LRU | 599.97 | 578.11 | 576.72 | 582.23 | +0.59% |
| Stop the world | Binary trees | 387.17 | 588.29 | 564.77 | 561.29 | -0.96% |
| Stop the world | LRU | 580.64 | 519.32 | 477.35 | 469.45 | -0.87% |

[Incremental settings](alloc_incremental.json) and [192 runs](alloc_incremental.csv)
are separate from [stop-the-world settings](alloc_default.json) and
[192 runs](alloc_default.csv). The large slowdown in the first six
incremental tree rounds did not recur. Incremental LRU has a small
unfavorable change. In these workloads, each timed WindAOT tree run
requested 1,354,238,160 bytes and observed 222 stop-the-world collections
or 429 to 430 incremental collections. LRU requested 300,100 bytes with zero
collections.

The allocator checks that the request plus an optional interior-pointer
byte fits the last thread-local size class before rounding. This avoids
overflow even near the native size limit. Large allocations use the existing
slow path. The changes leave list sizes, collection thresholds, zeroing,
allocation counters and dirty tracking alone. The
[allocation sweep](../../../ArrayGcChecks/README.md) passed 92 checks on
stock .NET and both GC modes in Windows x86 and x64 native builds, plus
the x64 upstream GC control.

[Five fresh CPU profiles](allocation-profiles.json) used the final binary.
Of 5,926 tree samples, 1,357 were in `GC_malloc`, 1,160 in `GC_mark_from` and
647 in `GC_build_fl`. The allocator and tracer remain the main targets for
future work. Sparse had 4,601 of 4,613 samples in the multiplication loop.
The transform, relaxation and decomposition routines accounted for
4,564/4,599 FFT, 4,445/4,461 SOR and 4,265/4,649 LU samples respectively.
Their inner loops still have data dependencies and checked array accesses.
Sampling was separate from timed runs.

To recheck every saved result and its paired ratios, run
`python -B evaluation/Performance/verify.py` from the repository root.
