# Windows x64 conditional unmanaged exports

**The isolated original method returned 100** on SDK NativeAOT 11.0.1
and WindAOT. This check covers one class from TrimmingBehaviors. The
full project also needs its descriptor and substitution inputs.

Use [the pinned Windows setup](README.md). Build a Release net11.0
executable with the original
[UnmanagedCallersOnlyAssociatedSourceType.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/UnmanagedCallersOnlyAssociatedSourceType.cs)
(SHA-256 `1b5cc452a5a56060eaf15274ee74113d5ded75f27826a98211fff79a665d5b07`)
and a file containing only
`return UnmanagedCallersOnlyAssociatedSourceType.Run();`. Use
`AllowUnsafeBlocks=true`, `IlcExportUnmanagedEntrypoints=true` and
`NullabilityInfoContextSupport=false` as in the original project.

For each input, publish a control with
`-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64`.
Export the ordinary IL build with
`--platform windows --target x64 --runtime-pack $pack --reflection-discovery retained --reflection-members roots --generateunmanagedentrypoints $name`.
Here `$name` is the simple name of the main assembly. Repeat with
`--no-ildiet`. Build the generated CMake target `app` in Release,
run the PE and inspect its exports with `dumpbin /exports`.

| Input | Named application symbols on both compilers | SDK | WindAOT default GC / GC=0 / GC=1 |
| --- | ---: | ---: | --- |
| Original Run, ILDiet on and off | 6 | 100 | 100 / 100 / 100 |
| [ExportEvidence](../../ExportEvidence), ILDiet on and off | 14 | 100 | 100 / 100 / 100 |
| [Original SharedLibrary driver](shared-library.md), with both `--windows-library` and `--generateunmanagedentrypoints SharedLibrary` | 6 | 100 | 100 / 100 / 100 |

The original executable checked unconditional and allocated sources,
reflected generic allocations, rectangular and jagged arrays. It rejected
both unused sources and the array of a value type known only through
its type token. The additional probe checks every present symbol by
calling it and every omitted symbol by lookup. It covers base types,
an export that constructs a second source, a function pointer, a cast
without allocation, open and closed generic types, and array shape.

Before the fix, explicit selection admitted a method for which ILDiet
retained only a signature. With ILDiet disabled it exported all nine.
The legacy policy without explicit assembly selection still exports all
nine and the original assertion fails on the first unwanted symbol.
Use explicit selection to request the NativeAOT-style root set.

[UnmanagedEntryPointsRootProvider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UnmanagedEntryPointsRootProvider.cs)
adds conditional dependencies. [RuntimeConstructableTypeDependencies](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/RuntimeConstructableTypeDependencies.cs)
unwraps array and pointer shapes that a loader can create from element
metadata. [MetadataEETypeNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MetadataEETypeNode.cs)
makes reflection-visible value types, delegates and arrays constructable.
WindAOT revisits pending method roots as new types become reachable.

Coverage is bounded by the available closed instantiations and the two
compilers' optimizer decisions. A separate exploratory input passed a
boxed empty struct directly to `GC.KeepAlive`. SDK NativeAOT omitted that
export, while WindAOT retained it. When the box escaped a non-inlined
method and its runtime type was observed, both compilers retained it.
The tests do not establish general parity for canonical loader templates.
