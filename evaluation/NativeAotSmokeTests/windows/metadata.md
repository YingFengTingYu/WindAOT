# Windows x64 reflection controls

These runs use the [Windows runner](README.md#reproduce) with the original
[SmokeTests at ee358105](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests),
MSVC 19.52 and the locked win-x64 source pack. The SDK NativeAOT 11.0.1
controls were published afresh with the runner's offline cache option. All
three returned 100. Their hashes are below. The runner verified the original
input files after execution.

| Project | SDK executable SHA-256 |
| --- | --- |
| AttributeTrimming | `86521f9c361cb1ff3fd3ac68b2e167b7a2aa793882af25a3c73889edb9eb9e8e` |
| Reflection | `b2cd85c35451465a77dae8c19db2b6bf27f9c186db1199189ff2878ce805f1d0` |
| Reflection_FromUsage | `a29992b91ccd073e5d3fc6dfb2f01f366387a4ab824f2e4f7a0ad04541adcf91` |

## Method attributes

The [NativeAOT attribute dependency algorithm](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/CustomAttributeBasedDependencyAlgorithm.cs)
conditions a method's attributes on the corresponding metadata reader.
Getting a method's name alone leaves that reader unused. WindAOT now skips
unread method attributes under the aggressive roots and usage profiles while
preserving constructors reached independently. Its reader detection remains
conservative. An attribute query on another kind of provider can still keep
method attributes. Default member retention is unchanged.

The original Release AttributeTrimming returned 100 in the full runner and
again with `DN2CPP_GC_INCREMENTAL=0` and `1` on the same executable.
Its managed SHA-256 was `203a6fd28d8815704ac05a9a30e33336993e844e1ad7c72887a38bf28785375c`
and native SHA-256 was `6679b92ef1a8344aef367b48a7ab3255d6807971cd1def50e5f0071351ee0289`.
The CoreCLR control terminated with `0xE0434352`. It does not trim method
attributes.

The first four [MetadataHandles](../../MetadataHandles/Program.cs) checks
also passed with SDK NativeAOT and with both WindAOT GC modes. They cover a
non-entry method, a type attribute, an unread method attribute and a second
attribute with an independent constructor call. Use a Release build with
`--reflection-discovery retained --reflection-members roots` and publish
the SDK control with `-p:EnableAggressiveTrimming=true -p:IlcTrimMetadata=true`.
