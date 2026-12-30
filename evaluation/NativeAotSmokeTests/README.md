# Upstream NativeAOT smoke checks (Linux x64)

For the separate Windows x64 harness, SDK NativeAOT control and results, see [Windows tests](windows/README.md).

This is a standalone WindAOT consumer harness, not a substitute for the Microsoft native test
runner or a claim that the full NativeAOT suite passes. It uses the original projects and C#
sources from [dotnet/runtime](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests),
commit `ee358105ac01d75539f3b08a5afd8230664af4ff` (MIT), matching the locked .NET 11.0.1
BCL. The pinned GitHub source archive is
`https://codeload.github.com/dotnet/runtime/tar.gz/ee358105ac01d75539f3b08a5afd8230664af4ff`.
The runner checks its SHA-256 before extracting only named files, preserves their original
contents/provenance, and copies upstream LICENSE.TXT and THIRD-PARTY-NOTICES.TXT.

## Reproduction

Run with Python 3.11+, the .NET 11.0.101 SDK, a verified WindAOT tool with the locked
Linux x64 source CoreLib runtime pack, CMake, Ninja and a Linux C++11 compiler on PATH.
Start from a new output directory. The harness restores against an empty feed, passes only
standalone SDK infrastructure properties, uses empty host NuGet for WindAOT export, retains
logs and hashes, and never rewrites the upstream source or final expected exit code of 100.

```sh
python3 evaluation/NativeAotSmokeTests/check.py \
  --archive /path/to/runtime.tar.gz \
  --tool /path/to/windaot \
  --runtime-pack /path/to/locked-source-pack \
  --out /path/to/new-output-directory
```

The check returns nonzero when a stage fails; report.json distinguishes source build, export,
native configure, native compile, native execution and source-integrity stages. CoreCLR runs
as an independent control, not a replacement for actual native execution. A native test is not
recorded as passed unless the unchanged test binary returns the official expected 100.
Tests with feature-specific initialization, NativeAOT-only metadata, native companions or
test-runner-specific properties need individual, explicit harness support.

## First verified checkpoint

WindAOT base `b9fe2c8c036dd42a138fdc2c44019faf5d01791e`, compiler tool built from it with
only the separate Linux CoreLib producer task-host fix (`b3401154911ba5378eaff1512a25977773c59836`).
Target Linux x64 (SysV AMD64 LP64), source CoreCLR 11.0.1-windaot.coreclr.linux-x64,
CoreLib SHA-256 `2e5433bfa80a3db4491a85c4dc41b2c65339ec67e7eb6975c7b8c080683e5764`.
The source pack was verified (1 target, 2 layers, 187 files) before use.

| Original project | Managed restore/build | CoreCLR | WindAOT export | Native run |
| --- | --- | --- | --- | --- |
| FrameworkStrings/Baseline | Pass | Pass (100) | Fail (2) | Not reached |

Both original source files retained their exact archive hashes. CoreCLR printed matching
null-reference and generic-interface-array exception strings, then resource names and exit
100. WindAOT export failed reproducibly on manual and scripted clean runs, with:

```text
error: Program.<Main>$: call to System.Type::GetInterfaceMap(System.Type) has no intrinsic mapping yet [chain: Program.<Main>$]
```

This is a general reflection API coverage gap (not an upstream-test or C++ compiler error).
No workaround, special casing, or substituted assertion was used. No native binary was built.
See the separate machine-readable pilot report. Standalone official SDK NativeAOT publish
was also attempted, but failed NETSDK1207 before compiling. That official binary control
is unverified; no comparison with official machine-code execution is claimed.

Only this one of the upstream projects has been attempted at this checkpoint.
`FrameworkStrings/UseSystemResourceKeys` needs a matching framework built with resource
keys; Exceptions needs the server-GC prerequisite under its specific conditions;
DynamicGenerics requires its original rd.xml; PInvoke requires its native companion.
These are not passed tests and have not been silently dropped from a denominator.

## Second checkpoint: independent reflection and exception tests

The same tool, source pack and unchanged upstream archive were used.

| Original project | Managed restore/build | CoreCLR | WindAOT export | Native run |
| --- | --- | --- | --- | --- |
| AttributeTrimming/AttributeTrimming | Pass | Throws Method as untrimmed | Fail (2) | Not reached |
| Exceptions/Exceptions | Pass | Pass (100) | Pass | Prerequisite unavailable (42) |

AttributeTrimming intentionally checks removal of an attribute from the entry method in
Release: the untrimmed CoreCLR control throws its original Method assertion. The locked-BCL
WindAOT export instead fails earlier on an unrelated reflection coverage gap:

```text
error: Program.Main: call to System.Reflection.MethodBase::GetCurrentMethod() has no intrinsic mapping yet [chain: Program.Main]
```

Exceptions preserves the original server-GC configuration, first-chance and unhandled
exception checks, filters, unwind and stacktrace assertions. CoreCLR returned 100.
WindAOT generated 2,769 reachable methods across eight C++ source units and built a
3,483,408-byte stripped Linux x86-64 ELF through 479 Ninja steps in 264.96 s. The generated
manifest explicitly recorded the source runtime pack origin, linux-x64, CoreCLR 11.0.1,
and exact locked CoreLib hash quoted above. Actual native execution returned 42 because
the unchanged first assertion requires Server GC when there is more than one processor.
That is a missing runtime prerequisite, **not** evidence that the later exception
semantics passed or failed. No assertion, processor count, or GC precondition was changed.

The runner now recognizes this particular upstream prerequisite result and supports
extracting the original Reflection and UnitTests project files (including original
`order.txt`); their results are pending. UnitTests contains an ILC-specific method ordering
check and its original runtime-async setting. The ordering file is preserved but mapping
ILC's code-order directive to WindAOT remains unimplemented; the harness must not silently
claim an equivalent configuration. CoreCLR is not a suitable oracle for all the
NativeAOT-specific assertions in these projects.

## Third checkpoint: Reflection, UnitTests and PInvoke

| Original project | Managed restore/build | CoreCLR | WindAOT export | Native run |
| --- | --- | --- | --- | --- |
| Reflection/Reflection | Pass | Fails first delegate reflection assertion | Fail (2) | Not reached |
| UnitTests/UnitTests | Pass | 5 of 9 internal groups pass; exit 1 | Fail (2) | Not reached |
| PInvoke/PInvoke | Pass | Aborts during string marshalling | Fail (2) | Not reached |

Reflection uses original source, with no changes to custom attributes or reflection tests.
The converter fails on the same missing general intrinsic observed in AttributeTrimming:

```text
error: TestIsValueTypeWithoutTypeHandle.Run: call to System.Reflection.MethodBase::GetCurrentMethod() has no intrinsic mapping yet
```

UnitTests includes original `order.txt`, all ten listed C# files, and its project-specified
runtime-async feature setting; the ILC-specific method ordering option is not implemented
in this harness. The nine internal groups in the unmodified CoreCLR control were BasicThreading,
Delegates, Generics, Interfaces, Threading, Devirtualization, StackTraces, Ordering and MiscTests.
Delegates, Interfaces, Threading, Devirtualization and MiscTests passed. That control is not
the NativeAOT reference for its ILC-specific ordering, generic expansion and stacktrace assertions.
WindAOT stops before native generation on the recursive generic method:

```text
generic instantiation nested 33 deep while instantiating TestSimpleGenericRecursion::RecurseOverStruct<...>: past the 32-level limit
```

The original deliberately exercises two recursion levels and also 100 levels (expecting
a runtime TypeLoadException at excessive depth), so unconditionally increasing the
compile-time bound does not solve the growing generic-instantiation cycle. The suite
does not require infinite specialized code generation. A general treatment of recursive
generics and bounded runtime loading/sharing is the relevant compiler capability gap.
No depth override, test substitution, or early-runtime exception workaround was used.

PInvoke required a standalone CMake project wrapper: the original upstream child CMakeLists
does not have a top-level minimum-version directive because the normal upstream test runner
supplies it. The adapter adds a separate parent project and uses add_subdirectory with the
unchanged original PInvoke/CMakeLists.txt and PInvokeNative.cpp. Its real shared library
builds/links successfully, and is loaded via its local directory for the original C# tests.
The initial isolated child-configure attempt failed before this wrapper, which is an
infrastructure failure, not a WindAOT defect. The original CoreCLR control reached string
marshalling after six earlier logged groups, then aborted with `munmap_chunk(): invalid pointer`.
No claims are made about the reason or official NativeAOT control without further evidence.
The actual WindAOT converter reported:

```text
error: PInvokeTests.Program.TestUnichar: P/Invoke PInvokeTests.Program.GetNextChar parameter 0 of type Char& is not marshallable — non-blittable array/struct or object marshalling is not supported yet
```

This is a general Unicode by-reference marshalling coverage gap. The companion is not
missing; its SHA-256 and the original source hashes are in the machine-readable report.
The selected project source, native source and upstream CMake file all remained unchanged.

Cumulative executed original projects: 6. All six managed builds succeeded; five WindAOT
exports failed, one complete native executable returned an explicit unmet prerequisite (42).
No complete native smoke project has yet returned 100. These figures count whole projects,
not individual assertions in their bodies. The official NativeAOT SDK binary control has
not been established; do not compare these results to a claimed Microsoft pass count.

## Fourth checkpoint: late-bound generic code, no-metadata-trim policy, GC handles

| Original project | Managed restore/build | CoreCLR | WindAOT export | Native run |
| --- | --- | --- | --- | --- |
| StackTraceMetadata/StackTraceMetadata | Pass | Fails original regression assertion | Pass | Fail (signal 6) |
| Reflection/Reflection_FromUsage | Pass | Fails original field metadata assertion | Fail (2) | Not reached |
| Preinitialization/Preinitialization | Pass | Fails original preinitialization assertion | Fail (2) | Not reached |
| DynamicGenerics/DynamicGenerics | Pass | 17 of 77 internal checks pass; 60 fail | Not attempted: rd.xml contract unmapped | Not reached |

StackTraceMetadata preserves its original InvariantGlobalization project setting; WindAOT
correctly reads the resulting runtimeconfig. The source-pack manifest is recorded in the
new machine-readable report. Actual C++ generation and native compilation succeeded
(478 Ninja steps, 248.68 seconds, nine translation units, 3,299,576-byte ELF), but the unchanged
runtime test aborts on a late-bound generic static-interface method:

```text
Unhandled exception. System.PlatformNotSupportedException:
BodyFoldingTest+IStaticInterfaceTargets::Test[BodyFoldingTest+StaticInterfaceImplementedTargetsClass2]
in StackTraceMetadata: this closed generic instantiation has no compiled code
```

The code calls two statically known generic instantiations, then performs
`GetMethod(...).MakeGenericMethod(GetStaticInterfaceImplementedTargetsClass2()).Invoke(null, [])`.
The argument helper returns a static typeof, but the reflection flow does not retain
the needed closed body/dispatch. The conversion warnings already identify this unrecognized
flow. The generalized fix should retain the discovered instantiation or ensure generic
sharing; do not add a static reference to the official test. The remaining stacktrace
assertions were not reached in this native run.

Reflection_FromUsage and Preinitialization specify IlcTrimMetadata=false, represented in
these WindAOT invocations by `--reflection-trim-level none` (metadata policy only, not a
claim to implement every ILC feature). Reflection_FromUsage still fails at GetCurrentMethod
during export. Preinitialization has a separate early general runtime gap:

```text
error: TestGCInteraction.Run: DependentHandle::.ctor is not modeled
```

The original exercises GC handles in addition to compiler-time static initialization.
CoreCLR does not preinitialize the tested type, so its assertion in this test is not
a WindAOT failure reference. No claim is made that WindAOT implements ILC preinitialization.

DynamicGenerics retains the entire original source project including excluded source files,
its nested Internal directory, and original rd.xml. That descriptor requires closed
generic method instantiations as well as reflection type/member roots. WindAOT has no
verified equivalent rd.xml adapter: the harness intentionally stops after managed
build and independent control instead of testing a silently weakened configuration.
The 17/77 CoreCLR count applies only to that stock run, not native WindAOT.

Cumulative: ten original projects' managed source builds succeeded; seven WindAOT exports
failed, two produced real native executables (one explicit unavailable Server GC prerequisite,
one actual runtime reflection/generic failure), and one descriptor prerequisite prevented
an equivalent native attempt. Zero complete native projects have returned 100 so far.
The two explicit SDK NativeAOT publish attempts, including the standard self-contained
linux-x64 publish settings, failed NETSDK1207: the SDK control remains unavailable.

The runner additionally lists resource-key, stripped-stacktrace, and baseline-intrinsics
projects; their distinct configuration prerequisites/contrast are explicit and results
are pending at this checkpoint. All results remain pinned to the same b9fe2c8c tool base,
not any subsequently updated main.

## Final pinned baseline checkpoint: resource-key and stripped-stack contracts, hardware policy contrast

| Original project | Managed restore/build | CoreCLR | WindAOT export | Native run |
| --- | --- | --- | --- | --- |
| FrameworkStrings/UseSystemResourceKeys | Pass | Keys match, resources-not-empty assertion fails | Not attempted: resource-key pack unavailable | Not reached |
| StackTraceMetadata/StackTraceMetadata_Stripped | Pass | Stack trace still present, exit 1 | Not attempted: stacktrace-stripping contract unmapped | Not reached |
| HardwareIntrinsics/X64Baseline | Pass | Size assertion fails | Pass | Size-policy contrast, exit 1 |

UseSystemResourceKeys has both original RESOURCE_KEYS define and UseSystemResourceKeys=true.
The stock run emits matching `Arg_NullReferenceException` and `Argument_ArrayGetInterfaceMap`,
then fails because four resource names remain in CoreLib. A true resource-keys framework build
must also remove such resources; the locked ordinary source pack is not that build.

StackTraceMetadata_Stripped specifies StackTraceSupport=false and STRIPPED. The unchanged
stock control still prints stacktrace metadata and returns 1. The equivalent WindAOT
configuration has not been mapped; neither project has been weakened to run.

The original HardwareIntrinsics/X64Baseline compiles/exports/links with the portable
WindAOT x86-64 policy. The SDK NativeAOT baseline policy differs (and the original
test also imposes an ILC binary-size range). Actual 3,533,008-byte stripped ELF ran
and returned 1 at its first unchanged size assertion: 3,450 kB, vs required 1,116,160
to 1,536,000 bytes. Native C++ build completed 480 Ninja steps in 293.17 seconds.
None of the later hardware/SIMD assertions ran. This is **not a SIMD correctness
failure** and does not establish an equivalent instruction-set configuration.
An exact-size target was not imposed on the generator and no Debug define or stripped
source workaround was used to skip the original Release assertion.

See [COVERAGE.md](COVERAGE.md) for the complete 29-project source inventory, distinction
between executable test projects and their library dependencies, final counts, and
prioritized general implementation work. Run `python3 evaluation/NativeAotSmokeTests/summarize.py`
to audit the 13 machine-readable reports and summarize stages. All results describe
the frozen compiler base b9fe2c8c, not the latest main.
