# Upstream NativeAOT smoke checks (Linux x64)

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
