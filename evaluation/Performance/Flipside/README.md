# Flipside offline replay and frame timings

This Windows x64 harness links the game's original `ReplayChecks.cs` and
`PerformanceChecks.cs` into a small .NET 11 console host. It uses the Release
`Flipside.Game.dll`, its WindEngine dependencies and the installed asset
catalog. The timed work exercises race physics, game logic, audio event
draining and CPU-side draw-list construction. It excludes windowing, GPU
presentation, network and sound playback. No game source, binaries or assets
are distributed here.

## Inputs

Use a matching game checkout and managed Release output. The tested pair
was Flipside 1.0.2, revision `b59fde9a294b20ce70e61a185ddebb42a2fba274`,
and WindEngine `0.1.0-preview.7`. The game library SHA-256 was
`5abc8e2cdec80de24d717d0d434e71a2e132a302ad9b7d4b4e98c77b09177d02`.
Provide the following directories.

- `-ChecksDir` points at the checkout's `tests/Flipside.Checks` directory,
  including both check sources and `Fixtures/*-dual.inputs`.
- `-GameDir` contains `Flipside.Game.dll`, `WindEngine.dll`, `Markdig.dll`,
  `NLayer.dll`, `StbImageSharp.dll`, `StbImageWriteSharp.dll`,
  `StbTrueTypeSharp.dll`, `ZstdSharp.dll` and the entire `wind-assets/` tree
  with `Flipside.catalog` and its bundles. Keep this build in place when
  measuring. ILC records the paths of the original dependencies.

Use the [parent harness's Windows toolchain](../README.md) and the same
locked, source-built Windows x64 CoreCLR 11.0.1 pack in both WindAOT tools.
From the repository root in an x64 developer PowerShell 7 session, set
`$gameDir`, `$checksDir`, `$baselineTool` and `$candidateTool` to your paths.

```powershell
$bench = "$PWD/evaluation/Performance/Flipside"
$run = "$PWD/artifacts/perf-game"
& "$bench/Build.ps1" -Out $run -Tool $baselineTool -Variant baseline -Jobs 3 -Seed -GameDir $gameDir -ChecksDir $checksDir
& "$bench/Build.ps1" -Out $run -Tool $candidateTool -Variant candidate -Jobs 3
python -B "$bench/compare.py" $run "$run/timings" baseline candidate --tracks 1 6 9 13 15 --rounds 8 --mask 8 --incremental 1
```

The seed step requires a fresh output directory. It builds a framework-dependent
CoreCLR host and publishes SDK NativeAOT for `win-x64` with `-O` and
`x86-64-v2`. The harness checks the entry IL and every local reference against
the NativeAOT response file and each WindAOT manifest. It verifies matching
fixtures and assets in every executable directory. WindAOT uses ILDiet, Unity
GC, MSVC Release `/O2`, `/arch:SSE4.2` and strict floating point on generated
units. The harness preserves game assertions and uses the project's existing
friend-assembly name.

## Reading the results

Before timing, each engine must pass the original 2,660-frame replay,
including the recorded trajectory SHA-256, score, winner and final state
`239D3D68`. A separate CoreCLR invocation supplies the expected solo and
split states for each requested track. Every timed run must match both states.
Track 1 at the tested revision gives `7F152E70` and `28502632`.

Each process handles one track, solo then split, with seed 37. In each mode
the game warms 200 frames and measures 1,000. It reports mean and p95 times
to 0.001 ms, and integer bytes allocated on the current thread per tick
and per draw. In split mode a draw covers both seats. Compare allocation
counters within a runtime because object layouts and accounting differ.
`samples.csv` repeats each process's wall time and Windows peak working set
on its two rows. Count them once per process. The wall clock also covers
startup, asset loading, warmup and output. `summary.json` reports medians
across processes for each track, mode and engine, including medians of the
per-run means and p95s. The check sources emit rounded timing values, so
small draw differences near the display precision need care.

The driver rotates tracks and balances engine positions. Use a multiple of
six rounds for three engines and a multiple of four for four engines.
`--wind-only` keeps the replay and state controls but times only the specified
WindAOT variants. Use `--incremental 0` in a fresh results directory to
exercise the other Unity GC mode. Choose a CPU mask appropriate to the host,
or omit `--mask` for normal scheduling. Run timed batches without concurrent
builds or other benchmarks.

The driver sets `DOTNET_TieredCompilation=0` for the child processes, as in
the fixed-work suite. Use `python -B verify.py path/to/summary.json` from this
directory to recompute every median and check replay answers, run order,
per-track states and paired process metrics. Archived pairs can use matching
`.json` and `.csv` basenames instead.

`seed.json` and each variant's `build.json` record wall times for the individual
build commands and sizes in bytes. CoreCLR size includes the entry IL and its
local managed dependencies, with the entry size also recorded separately.
The two AOT sizes count the executable only. None of these measures include
game assets, test fixtures, debug symbols or a system-installed CoreCLR.
WindAOT records generated C++ translation units and headers separately.
The CoreCLR build and NativeAOT publish each include the managed host build
and SDK restore. WindAOT export starts from frozen IL, with CMake configuration
and native compilation timed separately. All three reuse the prebuilt game.
