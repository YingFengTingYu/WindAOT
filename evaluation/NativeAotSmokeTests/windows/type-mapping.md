# Windows x64 interop type maps

**Both original map tests returned 100** on SDK NativeAOT 11.0.1 and
WindAOT. This is an isolated check of the two test bodies. It does
not count the other DeadCodeElimination checks or the full
TrimmingBehaviors suite.

Use [the pinned Windows setup](README.md). Compile the complete
[DeadCodeElimination.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/DeadCodeElimination.cs)
unchanged, SHA-256
`9cce38fd2085e6ba68030a76698e678d7d92c360ba8e101b83ba2915bc46e221`.
Use a net11.0 Release executable named TrimmingBehaviors with
`AllowUnsafeBlocks=true`, `IlcExportUnmanagedEntrypoints=true`,
`NullabilityInfoContextSupport=false`, `EnableAggressiveTrimming=true`
and `LangVersion=preview`. The separate driver calls the two original
void tests. Any failed assertion throws before the success return.

```csharp
DeadCodeElimination.TestInteropMapTrimming.Run();
DeadCodeElimination.TestInteropMapArrayTrimming.Run();
return 100;
```

Publish an SDK control with
`-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64`.
Export the managed build using
`--platform windows --target x64 --runtime-pack $pack --reflection-discovery retained --reflection-members roots`.
Repeat with `--no-ildiet`. Build the generated CMake target `app` in
Release and run each PE with default GC and with `DN2CPP_GC_INCREMENTAL`
set to 0 and 1.

| Input | SDK | WindAOT default GC / GC=0 / GC=1 with ILDiet both on and off |
| --- | --- | --- |
| Both original method bodies | 100 | 100 / 100 / 100 |
| [WindowsTypeMapping](../../WindowsTypeMapping) with a provider edge | 100 | 100 / 100 / 100 |
| WindowsTypeMapping with `-p:SkipTarget=true` | 100 | 100 / 100 / 100 |

The original tests select nine external rows and two proxy rows.
Array keys A, B, C, F, G and I resolve. D, E and H remain absent.
The tests also check that selected type names are available while
`RuntimeHelpers.GetUninitializedObject` throws `NotSupportedException`
for these metadata-only targets. The separate full
`DeadCodeElimination.Run()` driver exported the same map rows using
`--generateunmanagedentrypoints TrimmingBehaviors` with ILDiet on and
off. SDK analysis warnings included IL2026, IL2072 and IL3050.

For the independent probe, add
`--reference <managed>/WindowsMapProvider.dll --generateunmanagedentrypoints WindowsTypeMapping`.
Only the provider calls the map APIs. The application opts into one
group by assembly attribute. Other groups in the provider remain
invisible. Removing the edge produces empty maps, including when the
executable contains no references to the map APIs. SDK IL2067 is
expected for the negative activation check. With the edge enabled,
also omit the explicit export option in a separate WindAOT run.
`dumpbin /exports` shows `Always` for both compilers in explicit mode.
The legacy WindAOT policy keeps `Conditional` and `CastVector` as well.
The three GC runs in both ILDiet modes still returned 100.

The provider's `is CastOnly` check is enough for the conditional
`"cast"` external row. An export associated with `CastOnly[]` needs
metadata for the element type. The cast by itself cannot supply that
handle. With the maps enabled, WindAOT previously also exported
`CastVector` under explicit selection. The ILDiet and compiler passes
now distinguish these conditions and preserve actual token and
allocation evidence across closed generic arguments.

The [conditional export regressions](conditional-exports.md) also
returned 100 under both ILDiet settings and all three GC settings.
The isolated original test retained exactly six named application
exports and ExportEvidence retained fourteen, matching the SDK.
Re-exporting both map drivers produced identical generated C++ before
and after the cast fix, checked using the generated SHA-256 manifests.

## Implementation and bounds

The reference implementation defaults to the managed entry module in
[ILCompiler/Program.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler/Program.cs#L312-L324).
[UsageBasedTypeMapManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedTypeMapManager.cs)
collects the requested groups.
[ExternalTypeMapNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ExternalTypeMapNode.cs)
and [ProxyTypeMapNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ProxyTypeMapNode.cs)
select metadata symbols for the results. Dependencies use the rules
in [RuntimeConstructableTypeDependencies](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/RuntimeConstructableTypeDependencies.cs).

WindAOT previously fell through to the private CoreCLR type loader,
eventually reaching the unmapped `AssemblyLoadContext.IsTracingEnabled`.
The Windows desktop executable path now checks the first input's
metadata for declaration attributes while its PE is already open.
An executable without declarations can use empty maps on demand
without collecting type evidence or opening the Cecil catalog.
Explicit SDK entries retain their loader and activation policy.
See [the catalog checks](../../TypeMapping/README.md) for the graph
model, generic matching limits and handling of invalid metadata.
