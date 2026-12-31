# Windows x64 smoke controls

The [Windows x64 verification at 6c217496](verification.md) covers 19 selected original projects. WindAOT passed 17 with all three GC settings. Preinitialization reached a private CoreLib type missing from the locked pack. Exceptions requires Server GC on multiple processors. The [process records](verification.json) include the SDK controls, hashes and supplemental checks.

The [earlier compatibility round](round.md) records 14 original managed builds, 13 native executions and four full passes at `01d61023`. See [round.json](round.json) for stage exits, input and image hashes, GC repeats and the DynamicGenerics failures at that point.

[windows.py](../windows.py) runs the thirteen projects from the [Linux pilot](../COVERAGE.md) plus the original Win32Resources executable. It reads only the listed files from the same SHA-256 pinned dotnet/runtime archive. It checks the input files again after execution. The C# and native files, assertions, project conditions and return codes are unchanged. The Windows companion build supplies the upstream CMake host settings for Win32, including TARGET_WINDOWS and ole32.

## Reproduce

Each evaluated `RdXmlFile` must be in the pinned input set. The runner supplies it through `--rdxml` and checks the SHA-256 in `windaot.json`. To verify a standalone DirectiveRoots export, run `python evaluation/DirectiveRoots/verify.py --tool <windaot.exe> --runtime-pack <pack> --il <DirectiveRoots.dll> --project <export-directory>`.

The runner requests `--reflection-discovery retained` across all projects and verifies the generated setting. This makes discovery search the members left after trimming, as in NativeAOT's RuntimeTypeInfo queries. Use `--reflection-discovery strict` on the runner to compare WindAOT's normal diagnostic for incomplete tables. Trimming warnings remain visible in both runs. The baseline predates this option and used strict discovery.

Under aggressive trimming the runner also requests `--reflection-members roots` for regular projects and `--reflection-members usage` when MSBuild evaluates `IlcTrimMetadata=false`. This follows the distinction in NativeAOT's `UsageBasedMetadataManager.GetDependenciesDueToMethodCodePresence`. Both profiles keep explicit roots, recognized reflection selections, delegate targets and the delegate Invoke signature. Usage additionally exposes compiled application methods and fields accessed in reachable IL. The CLI default keeps WindAOT's previous behavior. Pass `--reflection-members default` to the runner for a comparison. Reports record the emitted profile.

The policy controls ordinary application method and field rows. Framework tables, property and event accessor contracts, generic type handles and custom attributes have separate retention rules. Full NativeAOT metadata equivalence is unverified. In particular, `--reflection-trim-level none` can expose a field that was never used.

Use [MetadataVisibility](../../MetadataVisibility/Program.cs) to compare the same IL with both modes. Publish the SDK controls with `-p:PublishAot=true -p:IlcTrimMetadata=true` and `-p:PublishAot=true -p:IlcTrimMetadata=false` respectively. Run the former with no arguments and the latter with `usage`. Export the Release assembly with `--reflection-discovery retained` and each member policy, then run the native programs with those same arguments. The expected return code is 100 for all four programs.

Use an x64 MSVC developer PowerShell with CMake, Ninja, Python 3.11+, .NET SDK 11.0.101, the [locked source pack](../../../tools/Bcl/README.md) and a WindAOT build. Use fresh directories. The optional Microsoft NativeAOT control requires the 11.0.1 Windows x64 runtime and ILCompiler packages in an offline NuGet cache.

```powershell
$runner = 'evaluation/NativeAotSmokeTests/windows.py'
$common = @('--archive', $archive, '--tool', 'artifacts/tool/windaot.exe',
            '--runtime-pack', 'artifacts/bcl/source', '--jobs', '3')
python -B $runner @common --out artifacts/smoke-controls --controls-only --nativeaot-packages "$HOME/.nuget/packages"
python -B $runner @common --out artifacts/smoke-win
python -B $runner @common --out artifacts/smoke-rerun --project FrameworkStrings/Baseline
```

The standalone SDK build supplies net11.0, x64, Windows, Release and the parent project's aggressive trimming setting. The original project selects compile items, defines, PDB mappings, resources, GC request and other options. Avoid embedding untracked files from a containing Git checkout. Some line records name synthetic source documents. The SDK publish graph receives TargetFramework through the build environment since outer restore drops the global property. No SDK support checks are overridden.

Each case stores evaluated MSBuild settings, source and IL hashes, logs, exit codes and report.json. The SDK control compiles independently from the same source. The CoreCLR control and WindAOT consume the ordinary managed build. The CoreCLR apphost owns the main image's Windows resources. The harness uses an empty NuGet cache for WindAOT.

Only the original native executable returning 100 can pass a full project. A configuration contrast stays separate. `--export-only` checks just export, `--controls-only` checks the SDK NativeAOT control when requested or otherwise CoreCLR. These modes never report a WindAOT runtime pass. A nonzero suite exit leaves the individual results available.

For the latest Windows work see the focused reports on
[dynamic generics](dynamic-generics.md), [method dispatch and ordering](dispatch.md),
[reflection metadata](metadata.md), [preinitialization](preinit.md),
[native marshalling](pinvoke.md), [threading](threading.md),
[exception events](exceptions.md), [startup hooks](startup-hook.md),
[native hosts](custom-main.md), [shared libraries](shared-library.md),
[conditional exports](conditional-exports.md), [Windows resources](win32resources.md),
[interop type maps](type-mapping.md), [descriptors](descriptors.md) and
[linker substitutions](substitutions.md).

## Windows interop entry points

From the repository root use the same x64 developer shell, locked archive
`$archive` and offline package cache as above. These examples use one
build job and fresh output directories.

```powershell
$inputs = @('--archive', $archive, '--tool', 'artifacts/tool/windaot.exe',
            '--runtime-pack', 'artifacts/bcl/source', '--jobs', '1',
            '--nativeaot-packages', "$HOME/.nuget/packages")
python -B evaluation/NativeAotSmokeTests/windows.py @inputs --out artifacts/interop-smoke --project PInvoke/PInvoke --project Win32Resources/Win32Resources
python -B evaluation/NativeAotSmokeTests/windows_hosts.py @inputs --out artifacts/interop-hosts
python -B evaluation/NativeAotSmokeTests/windows_hosts.py @inputs --out artifacts/interop-exports --project SharedLibrary --explicit-exports
```

The first command runs the existing smoke harness. Check the individual
CoreCLR, SDK NativeAOT and WindAOT exits in the reports. The
[PInvoke control](pinvoke.md) records a separate CoreCLR heap failure.
The [native host runner](../windows_hosts.py) requires the SDK control
and selects CustomMain, CustomMainWithStubExe and SharedLibrary by default.
Use repeated `--project` arguments to run a subset. It builds the original
host once for each selected project, reads the MSBuild host settings and
executes the same native entry point against both compilers' images.
The final command selects named exports explicitly in library mode.
See [conditional exports](conditional-exports.md) for the isolated
TrimmingBehaviors method and the independent export probe.

The host output contains `report.json`, the original source tree,
evaluated properties, compile logs, `sdk-exports.log` and `wind-exports.log`.
The executables under each project's `sdk` and `native/bin` directories
can be rerun directly. The runner requires exit 100 on SDK NativeAOT
and on WindAOT with default GC and `DN2CPP_GC_INCREMENTAL` set to 0 and 1.

Both host commands were verified with WindAOT `bae3e5c8`, fresh Ninja
build directories and one job. All four SDK runs and twelve WindAOT
runs returned 100. A separate check verified the original file hashes,
driver copies and all entries in each export's `SHA256SUMS`. The two
custom host SDK response files included `--splitinit`. The two shared
library configurations retained six application exports and no Main
entry point. The stub EXE configuration exposed `IncrementExitCode` and
`__managed__Main` on both compilers.

## Native export selection

To run the additional
[GenerateUnmanagedEntryPoints project](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/GenerateUnmanagedEntryPoints)
use the same shell as above. This project is outside the default SmokeTests set.
The offline cache also needs `xunit.v3.assert`, `xunit.v3.extensibility.core`
and their dependencies at 4.0.2.

```powershell
python -B $runner @common --out artifacts/export-selection --nativeaot-packages "$HOME/.nuget/packages" --project GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints
```

The adapter compiles the pinned runtime's
[XUnitWrapperGenerator](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/Common/XUnitWrapperGenerator)
sources against the SDK's Roslyn libraries for net11.0. Its standalone runner
owns the entry point and exit status. The project, both referenced projects,
the three test methods and the generator sources remain unchanged. The
adapter checks that all three Facts are called and that the SDK control
and the ordinary build use the same generated source.

The CLI option `--generateunmanagedentrypoints <assembly>` takes the
simple name of an application assembly. Listing one or more names limits
named exports to the primary assembly and those references. It follows
[ILCompiler's input and export roots](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler/Program.cs#L285-L298).
The default WindAOT desktop behavior is unchanged. This option does not
accept the ILC internal `,HIDDEN` qualifier.

CoreCLR returned 101 at the first required native export. With no assembly
selection WindAOT returned 101 at the third test because the second
reference also contributed an export. Applying the project's
`UnmanagedEntryPointsAssembly` item returned 100 with the same managed input.
The PE export table contained MainAssemblyMethod and ReferencedAssembly1Method.
Both reference DLLs remained in the input closure.

The clean runner build returned 100 on SDK NativeAOT 11.0.1 and MSVC x64
WindAOT with the default and both explicit GC modes. The two generated
runner sources had SHA-256
`7a07773563a3be967cfe07c9a6da6acc9116f27049b6d4729679806d11f4241b`.
The WindAOT executable had SHA-256
`a1ecd3391122da95990c858037539c08abaae0f3fdc5e36e4c146e6bb66f3ce6`.
The SDK reported xUnit trim and AOT analysis warnings. WindAOT reported
61 unresolved reflection sites in the initial focused export.

## Frozen first run

See the [Windows repair log](progress.md) for subsequent focused checks and original-project reruns.

[baseline.json](baseline.json) records WindAOT b10090b8 with the source-built 11.0.1 win-x64 CoreLib, MSVC 19.52, Windows x64. All 14 original managed builds completed. The UnitTests build was repeated with untracked source embedding disabled to allow the original virtual #line filenames. The SDK NativeAOT controls all returned 100, including all 77 DynamicGenerics cases. CoreCLR returned 100 in three projects. Its PInvoke control terminated with 0xC0000374 during string marshalling. The original companion and Microsoft NativeAOT pair passed.

| Stage | Original Windows result |
| --- | --- |
| Converter | Seven failures. GetCurrentMethod in three projects, GetInterfaceMap, Char&, direct DependentHandle construction, recursive value-type instantiation |
| Native execution | StackTraceMetadata lacked a reflected constrained static interface instantiation. Win32Resources failed resource lookup. |
| Prerequisite | Exceptions returned 42 at the Server GC check. Later assertions were never reached. |
| Policy contrast | X64Baseline exited 1 before SIMD checks. The native executable was 2,740,224 bytes against the test's 1,116,160 to 1,536,000 interval. The SDK control was 1,128 KiB. |
| Configuration pending | DynamicGenerics rd.xml, FrameworkStrings resource keys, StackTraceSupport=false |

The seven failures and four native outcomes refer to WindAOT. The original SDK controls remain independent. Neither preinitialization, metadata ordering, Server GC, CPU feature selection nor a particular executable size can be inferred from an export.
