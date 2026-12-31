# Static initialization on Windows x64

The unchanged [Preinitialization project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Preinitialization/Preinitialization.csproj)
requests `--preinitstatics` and `IlcTrimMetadata=false`. The Windows runner now passes that explicit ILC
request to WindAOT and checks the exported `preinitializeStatics` setting. The CLI option defaults to off.
It does not infer NativeAOT's optimization defaults or map unrelated ILC switches.

## Policy

* [PreinitializationManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/PreinitializationManager.cs)
  distinguishes static data, eager constructors and lazy constructors.
  [TypePreinit](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs)
  interprets IL with a budget and can reject an entire attempt. WindAOT reuses its bounded constant
  evaluator for non-generic application types on the console backend. It never loads the application into
  the compiler process. Unsupported instructions, exception regions, thread-static accesses, writes to
  another type and annotated fields leave the complete initializer on the normal lazy path.
* Integer computation, same-type static helpers, direct finite floating-point stores and interned string
  literals are supported. The generated image contains final scalar values. String references are fixed
  up from the ordinary literal pool before module initializers. Successful interpretation removes the
  first-use trigger and no longer requests a runtime body. An independent reflection root can still
  retain a declaration. In particular, [ReflectionMarker.MarkStaticConstructor](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/ReflectionMarker.cs)
  explains why an explicit `RuntimeHelpers.RunClassConstructor` can make the constructor visible even
  when ILC's verbose output confirms preinitialization.
* [InstructionSetHelpers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/InstructionSetHelpers.cs)
  selects x86-64-v2 by default and leaves AVX outside the optimistic set. WindAOT can run on older
  processors and honors `DN2CPP_CPU_FEATURES`. For direct stores of the baseline and AVX family
  `IsSupported` getters it emits a fixup using the same CPU token as a normal call after target-side CPU
  detection. Other getters, including opportunistic X86Serialize, remain lazy. No host CPU capability
  or new minimum instruction set is encoded in the exported project.

## Initial scalar and string support

The [Windows runner](README.md#reproduce) used the locked source-built CoreLib 11.0.1 win-x64,
MSVC, Release and two jobs on top of `4a4e63f4`. Both controls and the full run used
`--project Preinitialization/Preinitialization`. The original sources verified unchanged.
The managed DLL SHA-256 was `6460d99470fa8d171016625dd1a99f460254d8b21c4a9ea8f857dfa23f698c3b`.

| Entry point | Observed result |
| --- | --- |
| SDK NativeAOT 11.0.1 | 100 |
| CoreCLR | First preinitialization assertion at line 108 |
| WindAOT with explicit preinitialization | 0xC0000409 at line 209, TestPointers. Hardware intrinsics, string identity, exception and thread-static cases completed. |
| Same executable with `DN2CPP_CPU_FEATURES=none` | Same line 209 failure |

The independent [StaticInitializers probe](../../StaticInitializers/Program.cs) checks signed widths,
floating-point negative zero, string identity, a helper loop, reflection reads, explicit class
initialization, CPU masking and lazy fallbacks. Build Release and publish a separate win-x64 SDK
control with `-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1`. Export the managed DLL with
`--reflection-discovery retained --reflection-members usage`, with and without `--preinitstatics`.
Run CoreCLR and the default WindAOT build with the argument `lazy`. Run SDK NativeAOT and the
opt-in WindAOT build with no arguments. All four returned 100. Both WindAOT builds also returned
100 under `DN2CPP_CPU_FEATURES=none`. Incremental native builds reused the identical runtime source tree
after comparing the exported native file digests.

## Native pointers and primitive arrays

The next change after `da82530b` evaluates direct integer-to-native conversions, pointer arguments
and returns, and bounded single-dimensional arrays of integers or primitive pointers. As in
`TypePreinit`, a negative length, more than 8192 elements, a bad index or an unsupported operation
rejects the whole initializer. Allocation is charged against the shared work budget. The target C++
compiler supplies the native width. The startup code copies the image data to ordinary mutable GC
arrays and sets each reference through the write barrier, preserving both distinct objects and aliases.
This does not implement NativeAOT's frozen object heap.

Re-exporting the same upstream DLL on Windows x64 advanced through `TestPointers` and `TestConstants`
to the first failed assertion at `TestArray` line 283 (0xC0000409), with either default CPU detection
or all CPU features masked. The expanded independent probe checks signed pointer conversion,
pointer-array type identity, mutable aliases, distinct arrays, packed sub-word storage and a failing
initializer that must throw on first access. All four configurations above returned 100 again,
including both masked WindAOT runs. The original project still fails. No later assertions are counted.
