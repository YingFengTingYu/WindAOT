# Windows x64 verification at 6c217496

**17 of 19 selected projects passed** with default GC, stop-the-world GC and
incremental GC. All 19 Microsoft NativeAOT controls returned 100. The two
remaining WindAOT programs ran and returned different exit codes from their
controls. Each original project counts once, regardless of the number of
launches or internal test groups.

The [machine-readable record](verification.json) contains tool and image
hashes, source manifest digests, process exits and effective export settings.
This selection covers 13 SmokeTests from the [earlier Windows round](round.md),
the original generated-entry-point test, TrimmingBehaviors, StartupHook and
three native hosts. The earlier X64Baseline image-size result stays separate.
No SIMD result follows from a size check that stops before the SIMD tests.

## Results

The WindAOT column applies to all three launches. Each run used the
unmodified program's success condition. The shared-library tests run their
original C++ drivers.

| Project | Microsoft NativeAOT | WindAOT | Evidence |
| --- | ---: | ---: | --- |
| [DynamicGenerics](dynamic-generics.md) | 100 | 100 | All 77 names matched the SDK run, each exactly once. |
| [UnitTests](dispatch.md) | 100 | 100 | All nine groups ran through MiscTests, including generics, interfaces and [threading](threading.md). |
| [Reflection](metadata.md) | 100 | 100 | The roots profile reached TestArrayInitialize. |
| [Reflection_FromUsage](metadata.md) | 100 | 100 | The usage profile reached the same final test. |
| [AttributeTrimming](metadata.md) | 100 | 100 | Original attribute retention checks. |
| [GenerateUnmanagedEntryPoints](README.md#native-export-selection) | 100 | 100 | Three original facts with the upstream xUnit wrapper generator. |
| [PInvoke](pinvoke.md) | 100 | 100 | Identical stdout for 21 banners through Decimals, including nested structure marshalling. |
| [TrimmingBehaviors](trimming.md) | 100 | 100 | All six groups, including DeadCodeElimination. |
| [Win32Resources](win32resources.md) | 100 | 100 | Original test.res and native program. |
| StackTraceMetadata | 100 | 100 | Managed stack frames were present. |
| StackTraceMetadata_Stripped | 100 | 100 | StackTraceSupport was false and the trace was unavailable. |
| FrameworkStrings/Baseline | 100 | 100 | Default resource strings. |
| FrameworkStrings/UseSystemResourceKeys | 100 | 100 | Resource keys enabled. |
| [StartupHook](startup-hook.md) | 100 | 100 | One initialization with the original environment setting. |
| [CustomMain](custom-main.md) | 100 | 100 | Native static library linked into the executable. |
| [CustomMainWithStubExe](custom-main.md) | 100 | 100 | Original launcher and shared library. |
| [SharedLibrary](shared-library.md) | 100 | 100 | The native driver loaded the exported library. |
| [Preinitialization](preinit.md) | 100 | `0xC0000409` | Null reference in the private BCL type check. |
| [Exceptions](exceptions.md) | 100 | 42 | Server GC prerequisite on multiple processors. |

The integrated UnitTests run reached starvation detection, parallel work
items and work queue depletion. The [earlier threading report](threading.md)
records the isolated change before the other groups were fixed.
All 14 WaitThreadTests ran once in
each of the four UnitTests logs. Both explicit GC modes matched SDK NativeAOT
for ten StartupHook settings, including exit status, stdout and the initial
exception diagnostic. Without a hook the original program exits 0.

CoreCLR is a separate comparison. Its DynamicGenerics entry returned 60,
PInvoke stopped at string marshalling with `0xC0000374` and only
DependencyInjectionPattern passed in TrimmingBehaviors. Several of these
programs check NativeAOT-specific trimming or runtime behavior.

### Preinitialization

WindAOT completed the first 54 calls in the original Main. The next call is
[TestPreinitializedBclTypes.Run](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Preinitialization/Preinitialization.cs#L2176-L2184).
At line 2182 it looks up `ComWrappers+VtableImplementations` in CoreLib.
That private type exists in the SDK NativeAOT framework and is absent
from the locked CoreCLR pack. The lookup yields null and the original
assertion dereferences it. CoreCLR running the full application fails
earlier at the first preinitialization assertion on line 108.

The [independent driver](preinit-tail/Program.cs) referenced the identical
managed DLL. The isolated BCL check failed on CoreCLR and WindAOT. Bounds,
NaN comparisons and division overflow returned normally on SDK NativeAOT
and all WindAOT launches. A normal return from one void method is recorded
as 0. The full application still failed.

### Exceptions

The [original guard](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Exceptions/Exceptions.cs#L29-L35)
returns 42 before exercising the callbacks when multiple processors are
available and Server GC is inactive. WindAOT uses Boehm GC. The original
project requested Server GC. Separate child launches inherited real Windows
affinity masks of `0xff`, `0x05` and `0x01`. With one CPU both handlers ran
and the application's own handler exited 100. The one-CPU result is
supplemental. The parent process affinity was restored.

## Scope and reproduction

Use the [Windows prerequisites](README.md#reproduce) and the additional
[xUnit packages](README.md#native-export-selection). Choose a fresh output
directory per invocation. The CLI came from
`6c217496e59c232c38e1f33d48f2d24d187bda99`. Builds used Release,
MSVC x64 and .NET SDK 11.0.101. WindAOT used the
locked 11.0.1 CoreCLR pack.
The [dotnet/runtime source](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot)
was pinned to the same commit as the pack. For the fourteen windows.py
entries, set `$archive`, `$tool`, `$pack` and `$out` to absolute paths.

```powershell
$runner = 'evaluation/NativeAotSmokeTests/windows.py'
$options = @('--archive', $archive, '--tool', $tool, '--runtime-pack', $pack,
             '--jobs', '2', '--nativeaot-packages', "$HOME/.nuget/packages")
$selected = @(
    'DynamicGenerics/DynamicGenerics', 'UnitTests/UnitTests',
    'Reflection/Reflection', 'Reflection/Reflection_FromUsage',
    'AttributeTrimming/AttributeTrimming',
    'GenerateUnmanagedEntryPoints/GenerateUnmanagedEntryPoints',
    'PInvoke/PInvoke', 'Preinitialization/Preinitialization', 'Exceptions/Exceptions'
)
$resources = @(
    'Win32Resources/Win32Resources', 'StackTraceMetadata/StackTraceMetadata',
    'StackTraceMetadata/StackTraceMetadata_Stripped',
    'FrameworkStrings/Baseline', 'FrameworkStrings/UseSystemResourceKeys'
)
$first = foreach ($name in $selected) { @('--project', $name) }
$second = foreach ($name in $resources) { @('--project', $name) }
python -B $runner @options @first --out "$out/selected"
$selectedExit = $LASTEXITCODE
python -B $runner @options @second --out "$out/resources"
$resourcesExit = $LASTEXITCODE
```

The first invocation returned 1 and the second returned 0. The original
inputs were checked again after execution. For each repeat, run the
same verified `native/bin/<AssemblyName>.exe` from its project output
directory, with `DN2CPP_GC_STATS=1` and `DN2CPP_GC_INCREMENTAL` set to
0 and 1 in separate processes. Prepend the project's `companion/native`
to PATH when present. The [trimming](trimming.md), [startup](startup-hook.md)
and [host](custom-main.md) instructions cover the other five programs.
StartupHook reused the verified managed and SDK inputs and a matching
MSVC runtime build. Every full smoke project used its original assertions,
inputs and exit convention.

Source manifests hash the UTF-8 concatenation of one line per relative path
in ordinal order. Each line contains the lowercase SHA-256, two spaces, the
path from the runner's input record and an LF. Three native hosts share a
source manifest. Test name hashes use sorted names, each followed by LF.
Process exit codes in JSON are unsigned Windows values. File hashes identify
these builds and can change with paths, debug information and link inputs.

Export diagnostics remain significant. For example, Reflection and
Reflection_FromUsage reported 116 and 114 unrecognized reflection sites.
DynamicGenerics reported 632. Passing the selected entry points leaves
uncovered reflection paths and metadata policies unverified.
