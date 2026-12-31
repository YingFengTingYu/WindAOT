# TrimmingBehaviors isolated controls on Windows x64

The [project control](descriptors.md) retains the original Main. For each
isolated driver use a fresh net11.0 executable with preview C#,
`NullabilityInfoContextSupport=false` and `EnableAggressiveTrimming=true`.
Copy the listed [hash-checked files](trimming-controls.json) verbatim.
The only extra source is a top-level `return ClassName.Run();`, using
the class in the first column. Build Release and publish Release with
`-r win-x64 -p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1`.

| Class | Inputs | CoreCLR | SDK NativeAOT |
| --- | --- | --- | --- |
| DependencyInjectionPattern | DependencyInjectionPattern.cs and Dataflow.cs for Assert | 100 | 100 |
| Dataflow | Dataflow.cs | TestReturnValue line 62, expected 1 and found 2 | 100 |
| ILLinkLinkAttributes | ILLinkLinkAttributes.cs and ILLink.LinkAttributes.xml embedded under its original name | TestRemoveAttribute | TestDontRemoveAttribute |

The original Main does not call ILLinkLinkAttributes.Run. The standalone
SDK run fails the first nested type lookup. The SDK also reports IL2070
for GetMembers on an unannotated Type. GetMembers() searches public
members and the tested field is private. The full control therefore
does not verify removal of those attributes.

## Dictionary-based activation

The [NativeAOT reflection roots](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/RootingHelpers.cs)
include a constraint-compatible instantiation when available.
[HandleCallAction](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs)
also accounts for runtime type loader templates with reference arguments.
WindAOT needs the exact closed instantiations for this case.

Run the managed DLL with the locked win-x64 pack, `--reflection-discovery
retained --reflection-members roots`, then build the exported CMake
project with MSVC. The original dependency injection driver initially
failed to form NameProviderService<DataObject>. Tracking the Type pair
written into the private dictionary, the public constructor annotation
and the actual type request allows constructor dependencies to use
the registered open implementation. The three original checks pass
in both WindAOT GC modes with exit 100. Six unresolved reflection
diagnostics remain at the indirect lookup and activation sites.

[TypeMapActivation](../../TypeMapActivation/Program.cs) changes the key
and value argument order, uses two generic arguments, and registers
the same key in a separate unread dictionary. Check the exported
sources for absence of the unused constructor sentinel. The sentinel
and the unused constructor body were absent. CoreCLR, SDK NativeAOT
and WindAOT in both GC modes returned 100. SDK trimming diagnostics
include IL2055 and IL2072 for the indirectly recovered Type.

## Dataflow investigation

Enable `--stack-trace-line-numbers` with the matching portable PDB for
the standalone driver. Under the roots policy, WindAOT initially exposed
both constructors of PublicOnly at line 62. The C++ constructor table
and property accessor rows now use the selected MethodDefs. ProjectedActivation,
NamedInvocation, NativeLayoutMetadata and NecessaryAllocation each exited
100 with both GC modes.

Line 219 then exposed a missed attribute contract. NativeAOT's
[MethodMetadataNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MethodMetadataNode.cs)
processes custom attributes on reflected methods.
[AttributeDataFlow](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/AttributeDataFlow.cs)
handles fixed arguments, named fields and property setters. WindAOT and
ILDiet now process those contracts for listed methods even without
an explicit attribute read. The first seven Dataflow groups ran in
both GC modes. The next failure was TestArrayDataflow line 337, which
expected seven public array properties and observed zero.

The [NativeAOT binder](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/Dataflow/DynamicallyAccessedMembersBinder.cs)
starts an array property lookup at its managed base and treats those
members as inherited. WindAOT now retains the selected System.Array
properties and walks that base for array member discovery. The
[ArrayProperties control](../../ArrayProperties/Program.cs) checks
vector and multidimensional arrays, DeclaredOnly, DeclaringType,
ReflectedType and invocation. CoreCLR, SDK NativeAOT and both WindAOT
GC modes returned 100. The original Dataflow driver continued through
TestDynamicDependency to line 478 in TestDynamicDependencyWithGenerics.

The [NativeAOT dependency node](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/DynamicDependencyAttributesOnEntityNode.cs)
selects by documentation signature or member mask. On open definitions
the roots policy now combines those selections with direct lookups.
[OpenMemberDependencies](../../OpenMemberDependencies/Program.cs) selects
a single overload and a field by attribute, plus an independent named
method. SDK NativeAOT and WindAOT in both GC modes returned 100. CoreCLR
saw all four methods. The standalone Dataflow driver passed all six
generic dependency assertions and next stopped at line 570 in
TestObjectGetTypeDataflow.

### Object.GetType and type annotations

[NativeAOT](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs#L426-L488)
combines an allocation with a call on an annotated static receiver.
[The call handler](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs#L393-L483)
uses exact type information for a sealed receiver.
[Object_GetType](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tools/illink/src/ILLink.Shared/TrimAnalysis/IntrinsicId.cs#L28-L59)
also falls below the [threshold for scanning a method body](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/ReflectionMethodBodyScanner.cs#L37-L52).
In SDK probes a bare helper returning value.GetType() retained zero
methods. A GetMethod lookup in that helper triggered analysis and kept
the annotated method. The result held across all eight combinations
of parameter or field, sealed or extensible implementation, and direct
or indirect interface.

Under roots, WindAOT defers application type annotations until a
receiver and an allocated implementation meet. It applies the annotation
to the concrete type and annotated bases. The existing type flow
summary distinguishes bare identity helpers from methods that also
query members or use annotated type arguments or outputs. An ordinary
Type parameter alone does not request a scan. Only live sites in the
current instantiation contribute. This approximation
does not model every SDK trigger, such as a call carrying a diagnostic
attribute.

[GetTypeContracts](../../GetTypeContracts/Program.cs) checks the runtime
base, invocation of the single retained method, forwarding with and
without a parameter annotation and five other negative paths.
CoreCLR listed both methods. SDK NativeAOT returned 100 with an IL2070
warning on the deliberately opaque Type parameter. The control and
the unchanged Dataflow.Run driver both returned 100 in WindAOT default,
stop-the-world and incremental modes. The driver executed all 18 calls,
including the marshal intrinsics. Its export still reported ten unresolved
reflection sites. This isolated driver does not exercise the full Main
or its XML configuration.
