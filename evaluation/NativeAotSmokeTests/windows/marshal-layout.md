# Marshal layout discovery on Windows

The unmodified `TestMarshalIntrinsics` class from
[Dataflow.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/Dataflow.cs)
passed in isolation. The copied byte range begins at the indented class
declaration and ends just before the next indented class declaration,
`Regression97758`. Its SHA-256 is
`f019f279e29e2d3b24ba1332e8ed88a581e3fd56b5af2dbfd59a9c1c9dca60f3`.
A containing Dataflow class called its original void Run method and
returned 100 on normal completion. This isolates one case from the
larger TrimmingBehaviors project.

| Input | SDK NativeAOT 11.0.1 x64 | WindAOT x64 default / GC=0 / GC=1 |
| --- | --- | --- |
| Original TestMarshalIntrinsics | 100 | 100 / 100 / 100 |
| [MarshalLayoutRoots](../../MarshalLayoutRoots) | 100 | 100 / 100 / 100 |
| [Original PInvoke](pinvoke.md) | 100 | 100 / 100 / 100 |
| [FormattedRecords](../../FormattedRecords) | 100 | 100 / 100 / 100 |

The final two rows reused the earlier SDK controls. The WindAOT runs
rebuilt the applications with the same original companions, including
PInvokeNative.dll SHA-256
`e260e7e4ebd5a445796c8b1104ab285d669d7e9d51a0fff0e073762a9cc88b06`.
MarshalLayoutRoots also returned 100 with WindAOT x86 under all three
settings. No x86 SDK publish was used.

Use the [locked Windows setup](README.md), Release net11.0.
Publish the SDK control with `-p:PublishAot=true -r win-x64 -p:RuntimeFrameworkVersion=11.0.1`.
Run the ordinary managed build through WindAOT with
`--platform windows --target x64 --runtime-pack $pack --reflection-discovery retained --reflection-members roots`.
Use the same options with x86 and an MSVC x86 developer environment for
the 32-bit probe. Build target app through CMake and Ninja in Release.
The GC runs set `DN2CPP_GC_INCREMENTAL` to 0 and 1 in fresh processes.

## Observations

The original failed during conversion on a runtime Type argument to
OffsetOf. After dynamic lookup and class activation, the initial native
build still crashed while using the CoreCLR DestroyStructure path.
The final build routes the known Type through the same field cleanup
as the generic form. All four statically marshalled types supplied
lookup rows. The fifth type, held in a static Type field, did not.

Microsoft's [HandleCallAction](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs)
retains interop data for statically identified layouts and a constructor
for PtrToStructure. [Marshal.NativeAot.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/Marshal.NativeAot.cs)
validates arguments and [RuntimeInteropData](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/RuntimeInteropData.cs)
distinguishes missing fields from missing interop data. The probe checks
both exceptions, null inputs, private constructor invocation, two-byte
packing, native BOOL width, UTF-16 data and ownership of a native string.

Runtime field lookup covers statically identified layout owners. This run
does not establish full dataflow parity for arbitrary Type expressions.
The formatted-class read and non-generic DestroyStructure paths here need
a known Type. The generated record converter still excludes inherited
class layouts and callback fields for this read path.
