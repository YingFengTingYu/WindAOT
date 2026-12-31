# Official NativeAOT additional tests (Linux x64)

This extends the existing `evaluation/NativeAotSmokeTests` inventory beyond the `SmokeTests` directory. The exact upstream archive is .NET runtime commit `ee358105ac01d75539f3b08a5afd8230664af4ff`, SHA-256 `ff91e86727a1ce1cf744b25797ef7ae2046dc4c652ff8211647022d1e254fa86`, corresponding to the locked .NET 11.0.1 BCL. The implementation under test is WindAOT `9888b37b36c0ec2997498572cb8a989dd0e53c1b`, built fresh using SDK 11.0.101. All original source SHA-256s are preserved. The source CoreLib pack is `linux-x64`, SHA-256 `2e5433bfa80a3db4491a85c4dc41b2c65339ec67e7eb6975c7b8c080683e5764`.

`upstream-inventory.json` lists all 43 original project files: 33 top-level tests, 9 dependencies, and one aggregate runner. The original SmokeTests inventory contains 26 top-level tests; this adds seven top-level tests. The original success convention is exit **100**, not shell exit 0. A native test is only marked passing if the original test contract was exercised and returned 100. CoreCLR is a separate control, not an official NativeAOT machine-code execution oracle. No assertion or original project/source file was modified.

## First verified round

| Original additional top-level test | Result on Linux |
|---|---|
| Regressions/Runtime112629 | **Pass**. Original three projects compiled, original version-pinned Microsoft Xunit assertion assembly copied unchanged; CoreCLR exit100, WindAOT native exit100 twice. Both `A.B` and `A_B` assembly identities resolved as distinct types. `runtime112629-report.json` |
| StartupHook/StartupHook | **Native host startup-hook contract not satisfied.** Original csproj/runtimeconfig enables `System.StartupHookProvider.IsSupported`; original environment `DOTNET_STARTUP_HOOKS=StartupHook`. CoreCLR prints `Running startup hook` and returns100; WindAOT prints nothing and returns0 twice; generated ELF successfully linked. `startuphook-report.json` |
| CustomMain/CustomMain | Original managed project, original native static companion, and default WindAOT export succeed. Original native companion needs `IncrementExitCode` and `__managed__Main`. Default export emits `IncrementExitCode` and its own `main`, not `__managed__Main`. **Original native host contract not mapped; original program not executed.** `custommain-report.json` |
| CustomMainWithStubExe/CustomMainWithStubExe | Original managed project, native executable stub, and default WindAOT export succeed. Original stub requires shared library exposing `IncrementExitCode` and `__managed__Main`. Default Linux export does not supply that original shared host ABI. **Original native host contract not mapped; original program not executed.** `custommain-stub-report.json` |
| GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints | Not executed. Original `[Fact]` test requires the upstream generated test runner and specifically selected `UnmanagedEntryPointsAssembly=ReferencedAssembly1`. WindAOT already has internal `TranspileOptions.UnmanagedEntryPointAssemblies` and ILDiet preservation support, but the normal desktop CLI does not expose the explicit list (the current assignment is via Android SDK input). A normal all-export/default executable would not be equivalent. |
| AggregateExecutableLibrary/AggregateLibrary | Not executed. It tests an aggregate native library and executable shims, with a native validator exercising the aggregate (`IncludeInAggregateExecutable=true`). Ordinary separately compiled executables would not test this contract. Original test library runner and packaging remain prerequisites. |
| MobileSmokeTest/MobileSmokeTest | Not executed/target-inapplicable: the original project explicitly sets `CLRTestTargetUnsupported=true` unless `TargetsAppleMobile=true`, and requires the upstream merged runner. |

Two original tests were fully built and actually executed (one pass, one host contract gap). Two additional original managed/native companion projects and default exports were verified but were not executed under an inequivalent host. Two are pending adapter/runtime contracts, one does not target Linux. These are **not** a claim that all 33 top-level projects were freshly executed on this implementation.

## Reproduction

Download the original archive and pinned Microsoft Xunit assertion fork (the exact package listed in upstream `eng/Version.Details.xml`):

- Archive: `https://codeload.github.com/dotnet/runtime/tar.gz/ee358105ac01d75539f3b08a5afd8230664af4ff`
- Package: `https://pkgs.dev.azure.com/dnceng/public/_packaging/dotnet-eng/nuget/v3/flat2/microsoft.dotnet.xunitassert/3.2.2-beta.26257.113/microsoft.dotnet.xunitassert.3.2.2-beta.26257.113.nupkg`
- Package SHA-256: `ed5e94b5fd726cf3a737e393ce46453cf479003ad46b13fecc4c4c19a892b699`

All scripts validate archive hashes and require fresh output directories. Only the standalone SDK prerequisites are supplied in a generated `Directory.Build.props`; original C# and projects are unchanged. Do not use a surrogate assertion method.

```sh
python3 evaluation/NativeAotExpanded/check_runtime112629.py \
  --archive runtime.tar.gz --assert-package path/to/microsoft.dotnet.xunitassert.3.2.2-beta.26257.113.nupkg \
  --tool path/to/windaot --runtime-pack path/to/x64-pack --out report-runtime112629
python3 evaluation/NativeAotExpanded/check_startuphook.py \
  --archive runtime.tar.gz --tool path/to/windaot --runtime-pack path/to/x64-pack \
  --runtime-export report-runtime112629/native/dn2cpp-targets.cmake --out report-startuphook
python3 evaluation/NativeAotExpanded/check_custommain_contract.py \
  --case CustomMain --archive runtime.tar.gz --tool path/to/windaot \
  --runtime-pack path/to/x64-pack --out report-custommain
```

Use `--case CustomMainWithStubExe` for the other original native companion. The custom-host scripts intentionally stop before substituting a different host entrypoint; their nonzero script exit means the full original test did not pass. The StartupHook script preserves the original environment and reports native failure even if its executable returns normal shell code 0. Runtime reuse is permitted only when all original generated runtime and third-party source files match byte-for-byte.

## Current-version recheck of existing SmokeTests

The requested high-priority previous-failure cases were re-executed with the same fixed `9888b37b` compiler (fresh build from that exact revision), original pinned archive and locked Linux x64 source BCL. `check_smoke_current.py` maps the same metadata policy as the Windows test adapter: retained discovery and `roots` member retention unless the original project declares `IlcTrimMetadata=false`, in which case `usage` is selected. Original `RdXmlFile` input hashes are validated in the exporter manifest. The generated native runtime is reused only when its complete source tree matches the reference byte-for-byte. `DN2CPP_PCH=OFF` is a supported CMake build-only switch used to manage disk space; no test assertion, original input, or compiler semantic switch was modified. The original CoreCLR control was executed where applicable; a Linux SDK NativeAOT control was not established in this constrained environment (no clang and historical `NETSDK1207`), and the separately recorded Windows SDK NativeAOT control is cross-platform context only, not a Linux validation substitute.

| Original smoke project | Current Linux x64 result | Report |
|---|---|---|
| DynamicGenerics | 60/77 native subtests pass, 17 fail: exactly the same failure set in default, STW and incremental runs. Original rd.xml is consumed and verified. CoreCLR 17/77; it is not equivalent for these NativeAOT metadata assertions. | `smoke-dynamicgenerics-report.json` |
| AttributeTrimming | Generated, linked, ran; original Release `Method` attribute-trimming assertion aborts. Current-method reflection no longer blocks export. | `smoke-attributetrimming-report.json` |
| Reflection | Native execution passes ordinary and virtual delegate target checks, then aborts in `TestFieldMetadata.Run`. The individual field assertion cannot be identified from the observed output. | `smoke-reflection-report.json` |
| Reflection_FromUsage | With original usage policy proceeds through delegate and field checks to `TestContainment`, then `NeverUsedContainerType should not have an EEType`. | `smoke-reflection-fromusage-report.json` |
| Preinitialization | Native execution aborts at line 108, `TestHardwareIntrinsics+Simple1 is not preinitialized`. Original requires ILC `--preinitstatics`, which is an unmapped optimization contract; later semantic and GC assertions are untested. | `smoke-preinitialization-report.json` |
| UnitTests | Native result: BasicThreading thread-state 4/5, Delegates passes, Generics missing reflected `Synchronize`, Interfaces default variant ordering failure, Threading aborts at `RunMoreThanMaxJobsMakesOneJobWaitForStarvationDetection`. Subsequent groups not reached; original `order.txt` is preserved but ILC code-ordering contract unmapped. | `smoke-unittests-report.json` |
| PInvoke | Managed and unchanged original `libPInvokeNative.so` build successfully; export fails at `StructTest_Nested` with by-value `NestedStruct` non-blittable/recursive string-containing layout. No native app execution. CoreCLR aborts independently during original string-marshalling checks. | `smoke-pinvoke-report.json` |
| Win32Resources | Original evaluated `TargetsWindows=false` and `CLRTestTargetUnsupported=true`, explicitly excluded on Linux. Not run and not counted as a failure. | `smoke-win32resources-target-report.json` |

**Scope accounting:** all eight priority existing SmokeTests were checked. Six generated, linked and actually ran, one stopped at export, one is upstream-excluded. Combined with the additional cases above, eight original executions occurred (one full pass, five compatibility/runtime assertion failures, two explicit original feature/optimization contracts not satisfied); two custom-host original companion/export diagnostics, one exporter failure, and one explicit Linux exclusion were separately recorded. Partial subtests, configuration-dependent controls, and unexecuted cases are not counted as full project passes. The 17 DynamicGenerics failures matched the saved Windows result by count and matching named sets. No evidence was discarded when clearing build object caches; compiled native images, source hashes, emitted manifests and raw logs were retained locally, and normalized reports are in this branch.

Reproduction for a single case:

```sh
python3 evaluation/NativeAotExpanded/check_smoke_current.py \
  --archive runtime.tar.gz --tool path/to/windaot --runtime-pack path/to/x64-pack \
  --project DynamicGenerics/DynamicGenerics \
  --runtime-export report-runtime112629/native/dn2cpp-targets.cmake \
  --out report-dynamicgenerics --gc-both
```

Each case requires a fresh output directory. The runner stops before native build if free disk space is below its explicit threshold, records original target exclusions independently, retains actual exit codes, and never changes original success assertions. Under constrained disk, clean only regenerable objects and verified duplicate runtime source trees after the corresponding report is saved and verified.

## Final expanded round: all 33 top-level projects classified

[`final-linux-coverage.json`](final-linux-coverage.json) gives each original top-level NativeAOT project a disposition and exact evidence file/blob SHA. [`REPAIR_PRIORITIES.md`](REPAIR_PRIORITIES.md) groups the actionable issues for the Windows/main implementation work. The previously unexecuted FrameworkStrings baseline and resource-key configurations both returned100, and both enabled/disabled original stack trace configurations now returned100 on the fixed Linux version. Invariant globalization changed the stripped stack-trace runtime source set, so unsafe reuse was correctly refused and the unchanged export was separately built before the pass. See `smoke-frameworkstrings-baseline-report.json`, `smoke-frameworkstrings-resourcekeys-report.json`, `smoke-stacktrace-enabled-report.json` and `smoke-stacktrace-stripped-report.json`.

The original Determinism comparator returned100 under both CoreCLR and WindAOT, using actual `ld -r` object sets from 3-job and 1-job export/builds; all 17 generated files, 13 actual compiled objects and both combined 10,134,984-byte objects were byte-identical. This is classified separately as an adapted WindAOT object determinism pass, not validation of ILC's precise original single-object contract. See `determinism-report.json` and `check_determinism.py`.

Five previously unexecuted AVX-related variants ran the original assertions but stopped at the first Release executable-size gate (native images ~3.53–3.54 MB, original maximum 1.536 MB). No SIMD assertions were reached; all are explicitly policy contrasts, not equivalent ILC instruction-set/vector-width configurations or evidence of SIMD functional failure. AVX10v2 is explicitly upstream-disabled. The original ISA host prerequisite is recorded. The remaining original contracts were independently evaluated in `remaining-contract-audit.json`; they cannot be claimed as native executions by creating fake ILC debug info, replacing the native host or pretending ordinary executables form an aggregate library. The two historical Linux prerequisite/size results (Exceptions and X64Baseline) were not repeated, as instructed.

Final counts: 18 current native executions, 5 original complete passes, 1 adapted pass, 5 compatibility assertion failures, 2 unmet original feature/optimization contracts after actual native execution, and 5 size-policy contrasts. All other 15 top-level projects have separate export, host, prerequisite, exclusion, or historical dispositions. See the final matrix for the complete distribution; it is not a pass/fail percentage over all official runtime APIs.
