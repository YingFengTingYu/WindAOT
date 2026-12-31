# ILLink substitutions on Windows x64

The unmodified [FeatureSwitches.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/FeatureSwitches.cs)
returned **100** under SDK NativeAOT 11.0.1 and WindAOT. This checks one of
the six calls in the upstream [Main.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/Main.cs).
The [full project controls](descriptors.md) and [source hashes](trimming-controls.json)
are separate evidence.

## Observations

The isolated Release driver contains only `return FeatureSwitches.Run();`.
It uses the original assembly name, the three substitution documents and the
four named data resources from the original project, unchanged. CoreCLR
exposed the untrimmed nested type and threw in SanityTest. Both native
implementations printed `Resource list` followed by just `KeptResource`.
The ordinary managed input SHA-256 was
`76481336d16fe99a3ee1bcde62899dd078c7bf1df155611f0b4dc08c1ba70eb6`.

| Entry point | CoreCLR | SDK NativeAOT | WindAOT | WindAOT without ILDiet |
| --- | --- | --- | --- | --- |
| Original FeatureSwitches.Run | 0xE0434352 | 100 | 100 | 100 |
| [LinkerSubstitutions](../../LinkerSubstitutions/Program.cs) | 1 | 100 | 100 | 100 |

WindAOT results include default, `DN2CPP_GC_INCREMENTAL=0` and `=1`.
The original feature driver continued to warn about reflection through Type
parameters. The companion also tests overloads, enum names, negative constants,
argument evaluation, delegates, reflection invocation, a feature guard
overridden by XML and both normal and exceptional exits from a live finally.
The tool refused DTDs, an overflowing Int32 value and field initialization
via `initialize="true"` with exit 2 and no output manifest.

## Reproduce

Build the companion with `dotnet build evaluation/LinkerSubstitutions -c Release`
and publish the control with `dotnet publish evaluation/LinkerSubstitutions -c Release -r win-x64 -p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1`.
In an x64 Visual Studio shell, use the managed build as input, a locked runtime
pack and fresh output directories. Repeat with `--no-ildiet`.

```powershell
$project = 'evaluation/LinkerSubstitutions'
& $tool "$project/bin/Release/net11.0/LinkerSubstitutions.dll" --runtime-pack $pack `
    --platform windows --target x64 --reflection-discovery retained --reflection-members roots `
    --substitution "$project/first.xml" --substitution "$project/second.xml" `
    --feature Sample.Blue true -o $out
cmake -S $out -B "$out/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DWINDAOT_BUILD_ARCH=x64
cmake --build "$out/build" --target app
& "$out/build/bin/LinkerSubstitutions.exe"
```

For the original driver use the same build settings, set AssemblyName to
`TrimmingBehaviors`, and reference FeatureSwitches.cs directly. Copy the
project's ILLink.Substitutions.xml EmbeddedResource item, both IlcArg items
and the resource items named RemovedResource1 through RemovedResource3 and
KeptResource. Pass the two original NonEmbedded.ILLink.Substitutions files in
project order in place of first.xml and second.xml. Omit the companion feature.

## Contract and limits

The [substitution parser](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/BodySubstitutionParser.cs)
and [provider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutionProvider.cs)
distinguish explicit stubs from feature-derived getters. WindAOT binds
application definitions after any token remapping. Managed void, Boolean,
Int32 and local Int32 enum stubs use the same replacement IL for reachability,
preinitialization and code generation. Throwing replacements and field
initializer rewriting are unsupported. Framework substitutions keep their
existing target-specific policies.

The [IL provider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs)
uses static field values as branch evidence. They must agree with actual
storage. An exploratory companion with contradictory initialization reached
the SDK's infinite loop for an unreachable block and was stopped. It is
excluded from the successful comparisons. WindAOT folds direct, zero-argument
static calls and field loads in the same module at boolean or equality branches.
It retains the producers and all required exception dispatch points.
The [resource policy](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/ManifestResourceBlockingPolicy.cs)
blocks linker XML and combines named removals from separate documents.
