# Fixed-work runs of public .NET benchmarks

The driver uses unmodified source blobs from
[dotnet/performance](https://github.com/dotnet/performance/tree/e9a1472b46311f667a12cd691e6bafd513322194/src/benchmarks/micro)
and [BenchmarkDotNet samples](https://github.com/dotnet/BenchmarkDotNet/tree/8905ee695955ec2b6d8417fa2674ea11fc878dc6/samples/BenchmarkDotNet.Samples).
The upstream repositories carry the sources and their license notices.
Clone both with Git and fetch the indicated revisions. Run in an x64 MSVC
developer PowerShell with the [parent toolchain](../README.md). Keep
`$inputs` and `$out` outside this source directory, in fresh locations.

```powershell
$bench = "$PWD/evaluation/Performance"
python -B "$bench/Public/prepare.py" $performanceClone $benchmarkDotNetClone $inputs
& "$bench/Build.ps1" -Out $out -Tool $baseline -Variant baseline -Seed -PublicInputs $inputs
& "$bench/Build.ps1" -Out $out -Tool $candidate -Variant candidate
python -B "$bench/measure.py" $out "$out/timing" baseline candidate --coreclr --public --incremental 1 --rounds 8 --mask 8
python -B "$bench/verify.py" "$out/timing/summary.json"
```

[PublicWork.cs](PublicWork.cs) calls each method directly from the same
fixed-work harness as the local kernels. These are measurements of the
benchmark bodies with a common driver. BenchmarkDotNet itself does not run
inside any measured process. [Bindings.cs](Bindings.cs) supplies inert
attributes and a deterministic seed for the two receiver distributions.
The sparse case calls the original inner kernel on five entries per row,
then hashes all results. Each run includes setup and result consumption.
The monitor case checks completion without exceptions. The other cases
check return values or output digests. Correctness tests remain separate.

Use `--cases` to select specific names from [measure.py](../measure.py).
With `--coreclr`, CoreCLR uses full JIT optimization from the first call
(`DOTNET_TieredCompilation=0`). Each block of N rounds puts each of the N
engines in every position. Windows samples include process lifetime peak
working set in bytes and the change in current-thread allocation counters
over the timed region. GC accounting differs between runtimes. Build
receipts separate publish, export, configure and compile/link time. Use a
warm package cache and run builds separately from timings. The CLR input
size excludes the installed shared framework. Native sizes exclude PDBs.

For separate CPU profiles use [Profile.ps1](../Profile.ps1) with
`-Case binarytrees`, `-Case isinst`, `-Case append` or the game build with
`-Case game`. Match the GC mode with `-Incremental 1` or `-Incremental 0`.
