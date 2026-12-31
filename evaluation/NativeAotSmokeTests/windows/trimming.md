# Original TrimmingBehaviors on Windows x64

[windows_trimming.py](../windows_trimming.py) builds the
[pinned project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/TrimmingBehaviors.csproj)
and executes its unchanged [Main](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/Main.cs).
Each invocation runs six groups in order. The runner checks every start
and result banner and the process exit. It runs both explicit GC modes
even if the default WindAOT execution fails.

## Clean build at 6c217496

SDK NativeAOT and WindAOT each passed all six original groups, including
`DeadCodeElimination`. A fresh build used two jobs and the default
preinitialization setting described below. The [32 input hashes](trimming-controls.json)
matched before and after the run. All five processes reached the end of Main.

| Runtime | Passed | Exit |
| --- | ---: | ---: |
| CoreCLR | 1/6 | 1 |
| SDK NativeAOT 11.0.1 | 6/6 | 100 |
| WindAOT default | 6/6 | 100 |
| WindAOT GC 0 | 6/6 | 100 |
| WindAOT GC 1 | 6/6 | 100 |

Only `DependencyInjectionPattern` passed on CoreCLR. WindAOT retained
`KeptResource` alone in the feature switch test. The [reachability and
metadata checks](dead-code.md) cover closed generic type tests, argument
handles and constructor annotations. Export still reported 36 unrecognized
reflection sites, 32 in application code and four in framework code.

| Image from this run | SHA-256 |
| --- | --- |
| Managed TrimmingBehaviors.dll | `6ca99f31a393115897bd6a1313cf3cefcd9b89943d6accd6fbe52398c5e60cc7` |
| SDK NativeAOT executable | `02aa10eb7e1cc583a2937e826b2bd25ee5e69b7b7401753f86625f3bb2bc208b` |
| WindAOT executable | `778e89c1827bd7816d119876576c03faebd9e0399f9870ca9de52fc1d87842ea` |

## Reproduce

Use a Windows x64 Visual Studio developer PowerShell with Python 3.11+,
CMake, Ninja, SDK 11.0.101 and the [locked source pack](../../../tools/Bcl/README.md).
Set `$archive` to the dotnet/runtime tarball identified by the
[32-file control record](trimming-controls.json). Use a new or empty
output directory. The package paths are read-only NuGet sources.
Supply the 11.0.1 win-x64 NativeAOT, ILCompiler, ILLink and runtime
packages and the xUnit 2.9.3 package closure. If xUnit lives in a
separate cache, add `--xunit-packages $xunitCache` to `$common`.

```powershell
dotnet build src/WindAOT -c Release -m:1 -o artifacts/trimming-tool
$runner = 'evaluation/NativeAotSmokeTests/windows_trimming.py'
$common = @('--archive', $archive, '--tool', 'artifacts/trimming-tool/windaot.exe',
            '--runtime-pack', 'artifacts/bcl/source', '--nativeaot-packages',
            "$HOME/.nuget/packages", '--jobs', '1')
python -B $runner @common --out artifacts/trimming
$exit = $LASTEXITCODE
$report = Get-Content artifacts/trimming/report.json -Raw | ConvertFrom-Json
$report.steps.wind | Select-Object exit, passed, complete, success
$report.steps.wind.frames
```

The reference package cache used Microsoft.NETCore.App.Runtime.win-x64,
Microsoft.NETCore.App.Runtime.NativeAOT.win-x64,
Microsoft.AspNetCore.App.Runtime.win-x64,
Microsoft.WindowsDesktop.App.Runtime.win-x64, Microsoft.DotNet.ILCompiler,
runtime.win-x64.Microsoft.DotNet.ILCompiler and Microsoft.NET.ILLink.Tasks,
all at 11.0.1. Its xUnit, core, assert and extensibility packages were
2.9.3, with xunit.abstractions 2.0.3 and xunit.analyzers 1.18.0.
Restore uses an empty per-run package directory.

The default maps the SDK's single-module Release `-O` to
`--preinitstatics`. The [ILCompiler policy](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler/Program.cs#L483-L485)
enables this optimization unless explicitly suppressed. To compare with
WindAOT preinitialization disabled, run the following in another output
directory. The SDK control keeps its original optimization settings.

```powershell
python -B $runner @common --out artifacts/trimming-no-preinit --no-preinitstatics
```

## Inputs and checks

- Extraction checks the archive SHA-256 and each source hash, including
  all project files and XML. The report checks these files again after
  execution. Generated DLL and PDB hashes describe this build. Output
  paths can differ from the earlier control run.
- The isolated build supplies the parent project's net11.0 Windows x64
  Release settings, aggressive trimming, preview C#, unsafe compilation,
  the TestLibrary project path and the Arcade xUnit version property.
  Project-specific intermediate paths keep the three adjacent project
  files independent. The original source selection and Release conditional
  branches remain in effect.
- `evaluated.json` records the compiler defines, library references,
  resources and external inputs. MSBuild builds the original Library,
  ShimLibrary and CoreCLRTestLibrary projects. The runner checks all
  seven logical resource mappings, including the three embedded
  ILLink XML files. The original Main does not call
  `ILLinkLinkAttributes.Run`. See [isolated controls](trimming-dataflow.md)
  for the separate limitations of that test.
- CoreCLR and WindAOT share the managed Release output. The SDK control
  is an independent NativeAOT 11.0.1 publish. The runner checks the ILC
  response file for its three library references, descriptor, both
  ordered substitutions, export, optimization and reflection settings.
- WindAOT receives all three references, the external descriptor and
  both substitutions in project order, retained discovery, roots
  metadata, unmanaged exports for TrimmingBehaviors and the original
  nullability switch. The harness verifies these settings and input
  hashes against `generated/windaot.json`. It requests WindAOT source
  lines from the adjacent portable PDBs for diagnostics. Use
  `--no-stack-trace-line-numbers` to disable that diagnostic option.
- `report.json` records commands, per-group outcomes, original process
  exits, source locations, package versions and hashes. Inspect
  `wind.log`, `wind-gc0.log`, `wind-gc1.log` and their matching `.err`
  files. GC statistics identify the explicit stop-the-world and
  incremental runs. The CoreCLR baseline is checked separately because
  it lacks trimming and native exports. The wrapper exits zero only
  for the recorded CoreCLR baseline plus all six successes and exit
  100 in the SDK control and all three WindAOT runs.

## Earlier clean build at e1efb28e

The default command ran with one build job, SDK 11.0.101 and NativeAOT
11.0.1. All five processes completed the six original calls. The GC logs
confirmed stop-the-world and incremental collection. All 32 source
hashes matched after execution.

| Runtime | Passed | Exit | Failed groups |
| --- | --- | --- | --- |
| CoreCLR | 1/6 | 1 | All except DependencyInjectionPattern |
| SDK NativeAOT | 6/6 | 100 | None |
| WindAOT default | 5/6 | 1 | DeadCodeElimination |
| WindAOT GC 0 | 5/6 | 1 | DeadCodeElimination |
| WindAOT GC 1 | 5/6 | 1 | DeadCodeElimination |

The wrapper returned 1. Each WindAOT trace reached
[TestTypeEquals.Run line 554](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/DeadCodeElimination.cs#L553-L554).
The Release check found the nested type `Never` and ThrowIfPresent
threw at line 1495. Later checks within DeadCodeElimination did not
execute. The four subsequent groups ran successfully. FeatureSwitches
listed only `KeptResource`. The WindAOT export still reported 34
unrecognized reflection sites, including 30 in application code.

| Image from this run | SHA-256 |
| --- | --- |
| Managed TrimmingBehaviors.dll | `5ff14d4d88eda8097c81c29c86a5018aa22642ea6399e2e0890cd0b8551ab8b4` |
| SDK NativeAOT executable | `db9017f7632537d4a406c5ae64c23866c1c8d9420d5daf018b78b8d263527da0` |
| WindAOT executable | `bbc6635f5e0004abfacf270d5e684db50b732a559cd986a931b6b50fe46197eb` |
