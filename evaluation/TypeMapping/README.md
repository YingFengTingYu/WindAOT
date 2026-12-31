# .NET 11 interop type maps

This test exercises the compiler's Cecil catalog and ILDiet closure independently
of C++ code generation. It compares successful lookups with CoreCLR and checks
invalid directions separately. Run from the repository root with a .NET 11 SDK.

```sh
dotnet run --project evaluation/TypeMapping -c Release
dotnet run --project evaluation/TypeMapping -c Release -- --trim /path/to/empty/probe
```

The optional argument selects the frozen SDK 37.2.31 AndroidApp1 Release
NativeAOT x86_64 fixture. Supply the directory containing the 197 distinct DLLs
from the original ILC response file, including the generated type maps and the
target framework assemblies. Add an output directory to exercise trimming with
the sibling `../link/AndroidApp1.ilc.rsp` for feature switches and UCO export
assemblies. The probe neither builds nor launches the Android app.

```sh
dotnet run --project evaluation/TypeMapping -c Release -- /path/to/reference/managed
dotnet run --project evaluation/TypeMapping -c Release -- /path/to/reference/managed /path/to/empty/trim
```

## Integration contract

Use `TypeMappingCatalog.Read(entry, resolver, typeMapEntryAssembly)` with the
existing ILDiet load set before rewriting attributes. An explicit type map entry
assembly overrides the executable. Ordinary input assemblies and unmanaged
entrypoint roots do not implicitly contribute maps. Each assembly target edge
includes only the requested group, including when two groups share a provider.
The file-based `ReadFiles` helper owns the Cecil objects until disposed.
Compare keys within one resolver, retaining the defining assembly, nested types
and generic arguments. Cross-stage identities need the defining module and
original token plus any instantiation or signature shape.

Set `DietRequest.TypeMapEntryAssembly` to enable usage-based filtering. The
collector separates map attributes from ordinary reflection metadata, follows
reachable `TypeMapping.GetOrCreate…<TGroup>()` calls and iterates the two
directions alongside the existing graph until no further rows activate.
It re-emits selected attributes in original order. Use
`using var maps = result.OpenTypeMappings();` to read the output assembly
identities, including rewritten tokens. Consumers that already loaded
the result can call `TypeMappingCatalog.Read` on their own resolver instead.

For an executable whose map values need only a type identity, use
`DietRequest.UseEntryPointTypeMaps` (v2 XML `useEntryPointTypeMaps="true"`).
An explicit `TypeMapEntryAssembly` takes precedence. The executable
option leaves the export scope unchanged. See the
[Windows x64 map checks](../NativeAotSmokeTests/windows/type-mapping.md).

| Direction | Condition inside requested map | Result |
| --- | --- | --- |
| External, two arguments | Always | String to target type metadata |
| External, three arguments | Effective trim target is necessary | String to target type metadata |
| Proxy | Source is constructable | Source type to proxy type metadata |

ILDiet tracks executable type tokens, casts, allocations, closed base types
and ordinary generic bindings separately from passive attribute metadata.
Direct sibling parameters share an argument vector through forwarded calls.
The graph keeps selected constructors and virtual/interface implementations,
including callbacks referenced by `ldftn`. This is a conservative managed
closure. It does not reproduce NativeAOT's canonical loader templates, model
future dynamic generic instantiations or prove that every retained method
will be emitted in C++. The backend must reconcile its own runtime type set.

Duplicate keys invalidate their direction even when the two values match.
A missing target assembly invalidates both directions of its group. The raw
catalog exposes `ExternalError` and `ProxyError`. ILDiet currently rejects
requested invalid directions, copied providers and fallback instead of
publishing incomplete results. NativeAOT can emit deferred throwing stubs.

With either a type map entry or an explicit
`DietRequest.UnmanagedEntryPointAssemblies` list, the app and listed assemblies
supply named `UnmanagedCallersOnly` roots. Unnamed callbacks need an ordinary
dependency. Hidden exports still require a body. Visibility belongs to the
backend. Leaving both options empty preserves the existing seed policy. The
v2 XML fields are `typeMapEntryAssembly="..."` on the root and repeated
`<unmanagedEntryPointAssembly name="..." />` children.

In this SDK capture, the entry assembly is `_Microsoft.Android.TypeMaps`.
`TypeMapLoader.Initialize` requests both directions of `Java.Lang.Object`.
The original metadata yields 7,334 external candidates (7,319 conditional)
and 9,077 proxies for that group. The `Android.Runtime.JavaDictionary` group
has 648 conditional entries. These counts precede trimming. The probe prints
original Cecil tokens and assembly identities for the loader, group, activity,
proxy and callback methods. The trim probe rewrites
`Microsoft.Android.Runtime.NativeAOT`, checks the Activity constructor and
`OnCreate`, and verifies that both UCO callbacks, `RegisterNatives`,
`CreateInstance` and the proxy constructor have returning bodies. It also
checks the runtime exception marshaler. Look up keys directly in the official runtime
map. CoreCLR 11.0.1 throws `NotSupportedException` for its lazy map's Count.

## Official source used for comparison

dotnet/runtime 11.0.1, commit `ee358105ac01d75539f3b08a5afd8230664af4ff`,
under `src/coreclr/tools`.

- `aot/ILCompiler/Program.cs` selects the entry assembly.
- `Common/Compiler/TypeMapMetadata.cs` defines attribute traversal and errors.
- `aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs` requests maps.
- In the same compiler, `UsageBasedTypeMapManager.cs`, `DependencyAnalysis/ExternalTypeMapNode.cs`,
  `DependencyAnalysis/ProxyTypeMapNode.cs` and `RuntimeConstructableTypeDependencies.cs`
  define conditional dependencies. Those classes use the ILC type system and
  node factory. The extractor uses ILDiet's closed resolver and Cecil instead.
- `UnmanagedEntryPointsRootProvider.cs` defines export names and associated source conditions.
