# Windows x64 smoke controls

The [Windows compatibility round](round.md) records 14 original managed builds, 13 native executions and four full passes at `01d61023`. See [round.json](round.json) for stage exits, input and image hashes, GC repeats and the remaining DynamicGenerics failures.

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
[startup hooks](startup-hook.md), [native hosts](custom-main.md) and
[Windows resources](win32resources.md).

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
