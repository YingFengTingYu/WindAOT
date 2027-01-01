# WindAOT BCL compatibility tests

Research branch (based on main 0e432ae5f266d5847d085ac7f2179be8745fed53).
This complements, not replaces, `evaluation/NativeAotSmokeTests`.

Upstream: dotnet/runtime revision ee358105ac01d75539f3b08a5afd8230664af4ff, matching the existing .NET 11 reference source used for evaluation. Upstream test files remain under their original license. The reference and native test paths must use identical test bodies and assertions; adaptations of test discovery/build/runner are reported separately. Do not count skipped tests, project inventories, or successfully generated C++ as executed tests.

Microsoft documents a separate library-test lane for NativeAOT: [Running library tests](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/docs/workflow/building/coreclr/nativeaot.md#running-library-tests). Source projects are under `src/libraries/*/tests`; they are not the NativeAOT runtime smoke tests.

## Inventory

```sh
python3 evaluation/BclTests/inventory.py /path/to/runtime-source.tar.gz \
  --revision ee358105ac01d75539f3b08a5afd8230664af4ff \
  --out /tmp/bcl-test-inventory.json
```

Plan: begin with a pilot of unmodified System.Collections test sources and official xUnit assertions, then add MemoryMappedFiles and other libraries, respecting target and NativeAOT exclusions. Prefer a source-generated/direct invocation runner over reflection-based discovery inside native executables. Determine the actual case denominator from the discovered test manifest; record per-case reference status and WindAOT export, native build, actual run, timeout, and behavior difference separately. Use a modern Linux x64 baseline first; glibc 2.17, Windows/Win32, UWP and Store targets are distinct runtime configurations, not a combined pass count. Reuse test sources and discovery across them; isolate platform-specific providers/conditions.

The initial inventory does not yet claim any official BCL tests passed. No production runtime edits in this checkpoint.

## First pilot (direct Facts)

`pilot.json` pins two complete unmodified System.Collections upstream test files, five explicit Fact entry points, and exact official xUnit package bytes. The adapter uses the actual xUnit Assert implementation (Microsoft .NET engineering package), not replacement assertion stubs. It generates only the entry point and project file. The five selected Facts are invoked in independent processes and compared against the same managed test assembly. This is deliberately a small direct-call pilot; it does not implement all xUnit discovery, theories, conditional filters or official test fixtures yet.

Use the package URLs in `pilot.json` to obtain the exact three nupkg files. Pass the containing directory and the pinned upstream source archive or checkout:

```sh
python3 evaluation/BclTests/pilot.py --source /path/to/runtime-source.tar.gz \
  --packages /path/to/pinned-packages --work /tmp/bcl-pilot --invariant
```

With `--tool /path/to/windaot.dll --runtime-pack /path/to/locked-pack`, the pilot also exports the same assembly, uses Ninja/CMake to compile it for Linux x64, and runs its five cases individually. `--stage-only` enables reuse by other target-specific adapters. These five tests are a subset, not a claimed library coverage percentage.

First verified reference result: five out of five CoreCLR (.NET 11.0.1) tests passed using the generated adapter; see `pilot-reference.json`. Native execution is now recorded in the native direct-Fact result below.

## Upstream runner compatibility lane

The real upstream NativeAOT library-test path (not just the runtime smoke tests)
is defined in `eng/testing/tests.singlefile.targets`: it sets `PublishAot`,
uses `SingleFileTestRunner.cs`, real xUnit v2 discovery and execution, plus
`default.rd.xml` and `ILLink.Descriptor.xunit.xml` retention.
This is the preferred scalable route once its framework dependencies work.
We preserve all three upstream files by exact source hash. The candidate
xUnit runner package version is 2.9.3 (not a reconstruction of the whole
Arcade-based upstream build).

```sh
python3 evaluation/BclTests/official_runner.py \
  --source /path/to/runtime-source.tar.gz \
  --packages /path/to/pinned-xunit-v2-packages \
  --assert-packages /path/to/pinned-microsoft-assert-package \
  --work /tmp/bcl-official-runner --invariant
```

Use `--tool` and `--runtime-pack` to also attempt the native export and
execution. The adapter retains the original source, descriptor/rd.xml, and
roots both selected test classes; the missing Microsoft.DotNet.XUnitExtensions
dependency is recorded (not needed by these five plain Facts).

The unmodified official runner automatically discovered and passed 5/5
selected cases on CoreCLR. WindAOT at main 0e432ae failed before native
execution: `Xunit.MemberDataAttributeBase.GetFieldAccessor` calls
`System.Reflection.TypeInfo.get_BaseType`, which lacks an intrinsic mapping.
This is a test-runner compatibility blocker and **not five failed BCL
cases**. The explicit direct-Fact lane remains useful while addressing such
metadata/runner gaps, and does not silently treat skipped/undiscovered
cases as passing. The evidence is in `official-runner-report.json`.

## Native direct-Fact result

The direct-Fact lane on the exact main 0e432ae source built a Linux x64 ELF
and actually passed all five cases (5/5 CoreCLR, 5/5 WindAOT; each case in
its own process). See `pilot-native.json`. The five include reference
equality semantics, reflection constructor visibility, runtime identity hash,
and PriorityQueue Dijkstra/Remove behavior. This successful lane does not
erase the separately recorded upstream-runner export blocker or imply any
coverage beyond the five selected cases.

## Legacy TypeInfo.BaseType regression

The targeted reflection fix recognizes the legacy TypeInfo getter MemberRef
as an alias of the existing System.Type getter. The fixture uses Mono.Cecil
only to recreate and verify that legacy IL call, then runs identical IL on
CoreCLR and WindAOT. The baseline fails at export on the precise getter;
the fixed compiler generates and builds an ELF, and all eight cases pass
with byte-identical output (class inheritance, object, interface, struct,
enum, array, string). See `typeinfo-basetype-report.json` and
`TypeInfoBaseType/check.py`.

The unchanged upstream runner now progresses past BaseType but fails at
export on a separate missing `TypeInfo.get_IsGenericType` mapping in
`Xunit.Sdk.AsyncUtility.IsAsync`. No upstream-runner native cases have yet
executed; the direct-Fact native 5/5 result remains separate.

## Full official runner native pilot: PASS

The first complete native runner build discovered all five expected Facts,
but all five failed before entering test bodies because metadata-only roots did
not retain executable test methods/constructors. See
`official-runner-native-first-report.json`.

The adapter now generates `test-type-roots.xml` with preserve=all for the
staged test classes, analogous to retaining the test assembly in the upstream
partial-trimming workflow. Upstream runner and test sources, xUnit assertions,
upstream linker descriptor and rd.xml are unchanged. The same input assembly
was re-exported, built, and actually run on Linux x64. All five discovered test
names and outcomes exactly match the CoreCLR control: 5 passed, 0 failed,
0 skipped, 0 errors, no missing or unexpected tests. See
`official-runner-native-pass-report.json`. This validates the pilot, not all
419 upstream projects or all xUnit theory/fixture scenarios. The codebase
contract and TypeInfo/Assembly enumeration fixes have separate native
regression reports.
