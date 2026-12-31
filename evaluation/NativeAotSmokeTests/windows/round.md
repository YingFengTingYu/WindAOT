# Windows x64 NativeAOT compatibility round

WindAOT `01d61023d8b366a4847d418a0c55188349f781fb` ran the same 14 projects as the [first Windows run](baseline.json). [Machine-readable results](round.json) include inputs, compiler hashes, stage exits, image hashes, sizes and the full list of failing dynamic generic cases. The [repair log](progress.md) separates focused compiler checks and intermediate reruns from these results.

## Reproduction and controls

Use [the Windows runner instructions](README.md#reproduce) and fresh output directories. This run built the Release CLI with `dotnet build src/WindAOT -c Release -o $toolDir -p:NuGetAudit=false` and ran the full project list with three jobs in the order recorded in `round.json`. The harness uses retained discovery and selects roots or usage from each project. The CLI defaults are unchanged. `Reflection_FromUsage` and `Preinitialization` requested usage through `IlcTrimMetadata=false`. The original DynamicGenerics directives were checked against the emitted digest. No application edits, alternate entry points, test-specific branches or changed success codes were used.

* The runtime archive is pinned to [ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests). Source hashes match the frozen inputs before and after execution. Both runs used the locked source-built 11.0.1 win-x64 CoreLib and the same pack catalogue. The exporter was given the pack explicitly. Only successful exports emitted a target and pack record.
* The managed PE files have different hashes. The runner now maps debug paths under `/_/SmokeTests/`. The per-assembly method body digests matched the frozen builds across all 4,540 bodies in the 14 entry assemblies. Each per-assembly SHA-256 streams the one-based MethodDef row number and raw body length as little-endian 32-bit integers followed by the raw body from the RVA, including the header and exception regions. Rows without code contribute a zero length. This comparison makes no claim about other metadata or PDB identity.
* The previously built SDK NativeAOT 11.0.1 controls returned 100 for all 14. Their saved exit records and executable hashes were checked again without publishing them again. CoreCLR ran on the new managed builds and returned 100 in three projects (Baseline, Win32Resources and Exceptions). CoreCLR used the ordinary apphost, including its Windows resources, and has different reflection and AOT assumptions.

## Final execution

All 14 managed builds succeeded. 13 exported, compiled, linked and ran on Windows x64. Only the four projects returning the official exit code 100 passed. The suite returned 1. The first run had seven export failures, three pending configuration mappings and four native executions with no passes.

| Original project | WindAOT result | Observation |
| --- | --- | --- |
| FrameworkStrings/Baseline | 100 | English exception messages matched. CoreLib still listed its strings resource and three linker XML files. The SDK NativeAOT control listed none. |
| FrameworkStrings/UseSystemResourceKeys | 100 | Printed resource keys and no CoreLib resources. |
| StackTraceMetadata | 100 | Ran with stack traces enabled, including delegate lookups. |
| StackTraceMetadata_Stripped | 100 | Ran the original disabled-stack-trace configuration. |
| DynamicGenerics | 17 | 60 of 77 passed. Fourteen failures reported missing code for closed generic instantiations. One lacked a jagged array constructor. Two had null references, one wrapped by TargetInvocationException. |
| PInvoke | Export exit 2 | The original C++ companion DLL built. Export stopped at StructTest_Nested. NestedStruct embeds an explicit-layout value with an LPStr at offset 24. Recursive native layout and string ownership for this by-value parameter remain open. No WindAOT executable was linked or run. CoreCLR exited 0xC0000374. |
| AttributeTrimming | 0xC0000409 | Reached the Release Method assertion after the current-method name check. MethodAttribute remained discoverable. |
| Reflection | 0xC0000409 | Passed the delegate target checks and threw in TestFieldMetadata.Run. The exception does not identify the individual assertion. |
| Reflection_FromUsage | 0xC0000409 | TestContainment found an EEType for NeverUsedContainerType. |
| Win32Resources | 0xC0000409 | GetIntValueFromResource reported a missing resource. |
| Preinitialization | 0xC0000409 | The first hardware intrinsics check required Simple1 to be preinitialized at line 108. |
| UnitTests | 0xC0000409 | Several groups reported failures before a worker assertion terminated the process. See details below. |
| Exceptions | 42 | Multi-processor Server GC prerequisite failed before the exception assertions. |
| HardwareIntrinsics/X64Baseline | 1 | The 2,741,760-byte image exceeded the 1,116,160 to 1,536,000 byte interval. The program returned before the SIMD checks. |

The four passing executables and DynamicGenerics were rechecked by SHA-256, then run as separate processes with `DN2CPP_GC_INCREMENTAL=0` and `1` and `DN2CPP_GC_STATS=1`. The GC diagnostics confirmed both modes. All four successes repeated in both modes. DynamicGenerics had the same 60 passes and 17 failures in all three runs. Partial cases do not count as project passes.

In `UnitTests`, BasicThreading reported four of five expected thread-state checks. Delegates completed successfully. Generics could not match the reflected `Synchronize` member in `TestSynchronizedMethods`. Interfaces failed in `TestDefaultInterfaceVariance`. A worker then failed `CheckedWait` in `RunMoreThanMaxJobsMakesOneJobWaitForStarvationDetection`. Threading did not complete and Devirtualization, StackTraces, Ordering and MiscTests were never reached.

Only the observed stages are covered. Later assertions in failed projects, SDK-specific optimization policies and other targets remain unverified by this run.
