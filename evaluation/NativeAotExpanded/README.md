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
