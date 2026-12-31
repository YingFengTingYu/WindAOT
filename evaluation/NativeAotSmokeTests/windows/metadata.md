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

## Runtime type handles and abstract slots

[TypeMetadataNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/TypeMetadataNode.cs)
requires an enclosing type's metadata. A method on a nested type can have
an invocation mapping while its enclosing type has no MethodTable.
[RuntimeTypeInfo.TypeHandle](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeTypeInfo.cs)
then requests a [NotSupportedException naming the type](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.Reflection.Execution/src/Internal/Reflection/Execution/PayForPlayExperience/MissingMetadataExceptionCreator.cs).
WindAOT records the distinction in the existing activation flags of application
types. Internal type descriptors remain available for metadata operations.

The [NativeAOT MakeGenericType scanner](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs)
roots exact instantiations when the arguments can be established locally.
A static field may have storage without a runtime handle for the closed
owner. WindAOT can infer a value type returned from a simple helper. The
trimmed profiles now use this inference for the type's identity alone.
The usage profile separately retains field accesses and called abstract
slots. For the latter see
[`GetDependenciesDueToVirtualMethodReflectability`](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs).

[TypeHandleVisibility](../../TypeHandleVisibility/Program.cs) returned 100
for both SDK controls and both WindAOT collectors in each profile. Use
the [MetadataVisibility build and run options](README.md#reproduce) with
this project. Five checks run in roots mode and six in usage mode. The
extra check reads the static field. The test also checks the exception type
and the type name in the diagnostic. This covers application class metadata
and specific generic cases. It does not establish handle parity for all
compound types, external assemblies or runtime-created generic instances.

For both original Reflection projects, the converter used the unchanged
Release assemblies from the control runner with the same pack and
`--reflection-discovery retained`. The ordinary assembly SHA-256 was
`88bed4f7569d0e24116afd52b10068ac0652249b13eb1ead47f0876672d03f3d`,
and the usage build's was
`07eb5538d081621a9d1e4adeced3becac7c2e54fbbb7b677f9464a66b2e943ef`.
The exports were compiled with the CMake Release app target, reusing
unchanged Ninja objects. Each native executable ran with both GC settings.
Both progressed through TestFieldMetadata, TestContainment and
TestInterfaceMethod. In the usage profile, before retaining abstract slots,
the first interface lookup reported a missing method. Both then stopped
with ArgumentException in TestByRefLikeTypeMethod.

## Open delegates on byref-like value types

[RuntimeMethodInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/MethodInfos/RuntimeMethodInfo.cs)
models the open receiver of a value type instance method as a reference to
the declaring type. WindAOT's synthetic receiver now preserves the byref-like
flag of that type when matching delegate signatures. The existing receiver
comparison and restrictions on boxing still apply.

[OpenRefStructDelegates](../../OpenRefStructDelegates/Program.cs) passed
four checks on SDK NativeAOT and both WindAOT GC modes using the roots options
above. It checks mutation of the original receiver, rejection of a by-value
receiver and a distinct generic instantiation, and a value type argument.
Both original projects now pass TestByRefLikeTypeMethod. They next failed
the mscorlib-qualified lookup in TestILScanner.

## Forwarded types in layered runtime packs

[NativeFormatRuntimeAssembly.GetTypeCoreCaseSensitive](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/Assemblies/NativeFormat/NativeFormatRuntimeAssembly.GetTypeCore.CaseSensitive.cs)
searches the requested assembly and follows a matching exported type.
The locked pack stores CoreLib and the framework facades in separate
directories. The original type-name snapshot looked only beside CoreLib
and missed forwarders in facades without a direct assembly reference.
Both snapshot paths now consult the selected target framework inventory.
The adjacent-file lookup remains available for builds without an inventory.

[FacadeTypeNames](../../FacadeTypeNames/Program.cs) returned 100 on SDK
NativeAOT and both WindAOT GC modes with the roots options. All five checks
passed, including two misses. A retained DateOnly resolves in System.Runtime
and remains absent in mscorlib. The original projects both passed
TestILScanner and TestUnreferencedEnum. The next assertion failure occurred
in TestTypesInMethodSignatures. This step covers Type.GetType lookups.
Assembly.Load uses a separate registry.

## Interfaces of a type reached through a signature

NativeAOT records [interface uses by definition](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/InterfaceUseNode.cs).
[UsageBasedMetadataManager.GeneratesInterfaceImpl](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs)
consults this set for metadata rows. WindAOT was counting both preliminary
application layouts and interface ancestry discovered through a signature
as independent uses. Trimmed profiles now use the existing deferred interface
closure for application layouts and keep the ancestry of independently
referenced and allocated owners. Explicit roots and dispatch uses still
participate.

The expanded TypeHandleVisibility returned 100 on the SDK and both WindAOT
GC modes in roots (9 checks) and usage (10 checks). The additions check
base types, one absent interface, one referenced directly and one whose
definition is used with a different type argument. Both original Reflection
executables passed TestTypesInMethodSignatures, TestAttributeInheritance
and Test113750Regression. The first failure moved to a NullReferenceException
in TestStringConstructor.

## Reflectively constructing strings

[CustomMethodMapper.String](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/MethodInfos/CustomMethodMapper.String.cs)
maps constructors to operations that return a new string. WindAOT attaches
selected CoreLib MethodDefs to the existing String type and routes the
managed character overloads through the same variable-sized allocators as
`newobj`. This covers character repetition, a character array and an array
slice. Pointer and span overloads remain outside this change.

[StringConstructorReflection](../../StringConstructorReflection/Program.cs)
passed seven checks on the SDK and both WindAOT GC modes in roots. The
tests include copying a range with an embedded null, metadata identity,
and the different exception wrapping of ConstructorInfo and ConstructorInvoker.
Both original projects passed TestStringConstructor and
TestAssemblyAndModuleAttributes. They next reported NullReferenceException
in TestAttributeExpressions.

## Compound types in custom attributes

[CustomAttributeBasedDependencyAlgorithm](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/CustomAttributeBasedDependencyAlgorithm.cs)
distinguishes the type of an attribute argument from a serialized Type value.
WindAOT now rebuilds pointer and array layers in order. TypeHandle checks
follow the element chain while reporting the full compound name. Speculative
boxing support for RuntimeHelpers.Box or array access can require struct
layout and synthetic helpers without granting a public handle.

[AttributeTypeExpressions](../../AttributeTypeExpressions/Program.cs) passed
seven checks in roots and usage on SDK NativeAOT and WindAOT with both GC
modes. Both originals passed TestAttributeExpressions, TestParameterAttributes,
TestPropertyAndEventAttributes and TestNecessaryEETypeReflection. The next
failures were TestNotReflectedIsNotReflectable under roots and
TestVTableOfNullableUnderlyingTypes under usage.

## Uninitialized nullable allocations

[RuntimeHelpers.GetUninitializedObject](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/CompilerServices/RuntimeHelpers.NativeAot.cs)
validates a closed Nullable<T> and allocates its underlying T recursively.
The runtime now uses T's initializer checks, payload size and virtual table.
[NullableAllocation](../../NullableAllocation/Program.cs) passed all five
checks under roots and usage on SDK NativeAOT and both WindAOT GC modes,
including a large struct with a nontrivial public constructor.

After integration with c40ab725, Reflection_FromUsage export stopped at a
separate missing ILDiet body for GenericMethod1 in TestGenericMethodOnGenericType.
This prevented a new full-project run at this step.

## Generic invocation inputs in ILDiet

NativeAOT [handles MakeGenericMethod](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs)
using concrete or runtime-determined dependencies.
[RootingHelpers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/RootingHelpers.cs)
also attempts constraint-compatible instantiations of reflected definitions.
WindAOT could already admit an exact generic invocation after forwarding
Type arguments from a helper's callers. ILDiet now observes these same
inputs for a constructed method used by Invoke. It binds each formal to
its possible types, leaving exact tuples to the compiler. Unresolved type
arguments alone do not grant a body.

[GenericInvocationInputs](../../GenericInvocationInputs/Program.cs) passed
direct and forwarded calls on SDK NativeAOT and both WindAOT GC modes
under roots and usage. SDK NativeAOT emitted IL3050 for the runtime Type
argument. Both originals exported successfully. Reflection_FromUsage
next failed TestILScanner because a helper with a runtime-computed method
name exposed a previously unreferenced member.

## Opaque method lookups

[ReflectionMethodBodyScanner.HandleGetField](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/ReflectionMethodBodyScanner.cs)
reads a field's annotation contract. A mutable static Type field's possible
initializer can guide execution without guaranteeing a metadata row under
roots. A direct typeof alternative in the same expression remains explicit.
Replaying a Type argument into a helper also no longer requests all methods
for an enumeration or an unknown name under either trimmed profile.

[FieldLookupVisibility](../../FieldLookupVisibility/Program.cs) passed six
checks on the SDK and WindAOT under roots and usage, both GC modes on
WindAOT. This includes an annotated field, an explicit branch alternative
and a computed method name. With the field and name changes,
Reflection_FromUsage passed TestILScanner, TestVTableOfNullableUnderlyingTypes,
TestInterfaceLists, TestMethodConsistency and TestGenericMethodOnGenericType.
It stopped in TestIsValueTypeWithoutTypeHandle at the nested enum.

After the forwarded enumeration change, MetadataVisibility passed in roots
and usage and NamedInvocation passed in roots with both GC modes.
The original Reflection passed TestSimpleDelegateTargets and
TestNotReflectedIsNotReflectable, then reported NullReferenceException in
TestGenericInstantiationsAreEquallyReflectable.

## Enum identities

The enum emitter has a separate activation record. It now applies the
same public handle eligibility check as other application types.
AttributeTypeExpressions passed nine checks in roots and usage on SDK
NativeAOT and both WindAOT GC modes, including the nested enum and a
value-constrained generic parameter. Reflection_FromUsage passed
TestIsValueTypeWithoutTypeHandle through TestCompilerGeneratedCode. Its
next stop was a missing closed instantiation in Test105034Regression.

## Method definitions shared by generic owners

[UsageBasedMetadataManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs)
uses the typical MethodDef as a conditional dependency for instantiated
owners. In roots, a listed method now exposes its row on other closed
owners with a separately reachable implementation. This does not request
new instantiations or expose unrelated methods.

GenericInvocationInputs passed on the SDK and WindAOT in both profiles
and both WindAOT GC modes. It invoked a value-type instantiation through
a row selected on a reference-type instantiation and checked an unrelated
direct call. Reflection passed TestGenericInstantiationsAreEquallyReflectable.
TestStackTraces then reported a missing parameter name on the first frame.

## Parameter names in stack traces

NativeAOT's [MethodNameFormatter](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.StackTraceMetadata/src/Internal/StackTraceMetadata/MethodNameFormatter.cs)
reads parameter names from the MethodDef when available. Shadow frames
for trimmed application code now include parameter names for retained
rows, including shared generic code. The existing signature formatter
still uses canonical or positional labels for some generic arguments.
The address-based fallback and default member policy are unchanged.

[TraceParameterNames](../../TraceParameterNames/Program.cs) passed four
checks under both SDK and WindAOT profiles with both WindAOT GC modes.
The original Reflection passed TestStackTraces and reached the same
Test105034Regression activation failure as Reflection_FromUsage.

## Generic activation through a projected Type

In the SDK control object for Reflection_FromUsage, MSVC dumpbin showed
OptionFactory<System.__Canon> constructor and Make symbols, the shared
interface dispatch map and a constructor for Gen<Atom>. The SDK can use
a shared template here. [HandleCallAction](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs)
describes this fallback for reference-type instantiations.

WindAOT now recognizes a static helper returning a constant slot of
`typeof(T).GetGenericArguments()` in its closed context. It follows up to
four simple helper bodies and keeps any unknown alternative. This supplies
an exact instantiation without widening template eligibility. The compiler
and ILDiet also follow [FlowAnnotations.GetMemberTypesForConstraints](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/FlowAnnotations.cs)
when applying the public parameterless constructor requirement of `new()`.
ILDiet retained one additional body in Reflection_FromUsage.

[ProjectedActivation](../../ProjectedActivation/Program.cs) selects the
second generic argument through a forwarding helper and dispatches through
an interface. Both SDK profiles and both WindAOT profiles and GC modes
returned 100. The SDK reports IL2071 for an unannotated input. WindAOT
continues to report the unresolved alternative at the generic activation
site. Reflection_FromUsage passed Test105034Regression and next reported
an unmatched MethodInfo in TestMethodsNeededFromNativeLayout.

## Method definitions required by native layout

The SDK's [GenericMethodsHashtableNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/GenericMethodsHashtableNode.cs)
requests [limited method metadata](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs#L247-L253).
The minimal [MethodMetadataNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MethodMetadataNode.cs)
keeps the declaring type and signature. Parameter details and attributes
have independent dependencies.

WindAOT records reached application generic methods by MethodDef. The
roots policy can now describe the method on another owner instantiation
without giving it an invoker, parameter names, default values or custom
attributes. A lookup through a mutable Type field has the same visibility
when another reflection API consumes its result. With usage retention,
mapping an opaque lookup by an exact name to a closed owner can discover
an already used MethodDef even if its body was reached later. An unresolved
alternative still produces a diagnostic.

[NativeLayoutMetadata](../../NativeLayoutMetadata/Program.cs) returned
100 for both SDK profiles and all four WindAOT profile and GC combinations.
The original Reflection and Reflection_FromUsage executables passed
TestMethodsNeededFromNativeLayout, TestActivationWithoutConstructor,
TestNestedMakeGeneric and TestCreateDelegate in both GC modes. Both
stopped in TestGetUninitializedObject. The final change to mutable field
consumers left both original C++ exports byte-identical.

## Uninitialized allocation from a necessary type handle

The SDK's [RuntimeHelpers.GetUninitializedObject](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/CompilerServices/RuntimeHelpers.NativeAot.cs#L282-L358)
requests constructor retention and checks the method table before
allocating. [RuntimeAugments.EnsureMethodTableSafeToAllocate](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/Augments/RuntimeAugments.cs#L74-L87)
rejects a method table retained solely for identity and casting.

WindAOT now carries the origin of a generic definition inferred from a
helper without a constructor contract. MakeGenericType can retain the
closed identity. This path alone cannot request constructors or allocation
for GetUninitializedObject, so the existing allocation guard applies.
Separate construction sites still enable allocation.

[NecessaryAllocation](../../NecessaryAllocation/Program.cs) failed on
the old compiler because it allocated through the necessary type handle.
It now returns 100 under both SDK profiles and all four WindAOT profile
and GC combinations. The positive cases include virtual dispatch on an
uninitialized nullable payload and an independently constructed type.
Both original executables passed TestGetUninitializedObject and subsequent
reflection invocation cases through TestCovariantReturnInvoke. They next
stopped at TypeConstructionTest. Narrowing the contract check to
constructor flags left the original exported sources unchanged.

## Value-type vectors

[HandleCallAction](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs#L237-L246)
requests a canonical array template for Array.CreateInstance. A value-type
vector needs an exact layout. A reflection-visible array token has its own
[construction dependency](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MetadataEETypeNode.cs#L55-L57).

For application structs, the roots and usage policies now distinguish an
array shape, an array handle needed in a generic method dictionary and an
array that can be allocated. A reachable vector token or allocation
supplies the latter. The change is confined to single-dimensional,
zero-based arrays of application structs. Enum and framework arrays keep
their existing runtime contracts. An inferred value type in a mutable
static Type field also no longer forces a generic instantiation's handle
solely because the field can hold null before initialization.

[ArrayConstructionHandles](../../ArrayConstructionHandles/Program.cs)
checks missing generic and array layouts, a dictionary-only array handle,
the direct factory over a struct, a vector token and an allocated vector.
Both SDK profiles and all four WindAOT profile and GC combinations returned
100. Before the fix WindAOT allowed all four operations in the original
negative cases.

Both original projects passed TypeConstructionTest, TestThreadStaticFields
and TestByRefReturnInvoke in both GC modes. The next call to Assembly.Load
failed for the mscorlib forwarding assembly.

## Assembly identity of retained forwarders

[AssemblyBinderImplementation](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.TypeLoader/src/Internal/Reflection/Execution/AssemblyBinderImplementation.cs)
binds against linked scopes and ignores strong names. The SDK's
[assembly type lookup](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/Assemblies/NativeFormat/NativeFormatRuntimeAssembly.GetTypeCore.CaseSensitive.cs)
follows a matching forwarder to the defining assembly.

The roots and usage registries now use the locked framework manifests for
the source scopes of emitted forwarders. No runtime file lookup is added.
Assembly.GetType begins in the receiver scope and accepts the target of
its retained forwarder. This supplies identity metadata for a facade,
without its resources or custom attributes.

The extended [FacadeTypeNames](../../FacadeTypeNames/Program.cs)
passed eight checks in both SDK profiles and both WindAOT profiles and
GC modes. The SDK and WindAOT returned the same mscorlib 4.0.0.0 neutral
identity and public key token b77a5c561934e089. Guid was visible through
the facade while DateOnly remained outside its forwarding surface.

## Activation from reflection-invokable signatures

Both original projects passed TestAssemblyLoad, TestEntryPoint and
TestLdtokenWithSignaturesDifferingInModifiers before reporting a missing
structure type handle in TestActivatingThingsInSignature.

The SDK's [ReflectionInvokeMapNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ReflectionInvokeMapNode.cs#L83-L117)
requests signature dependencies for callable methods. Metadata type
symbols for structs and arrays allow boxing and array construction.
WindAOT now records these dependencies when retaining an application
reflection invoker. A method's generic dictionary arguments continue
to be tracked separately.

[SignatureActivation](../../SignatureActivation/Program.cs) checks
delegate binding and invocation, RuntimeHelpers.Box and
Array.CreateInstanceFromArrayType from the parameters of a method
selected by name. It returned 100 for both SDK profiles and all four
WindAOT profile and GC combinations. The original roots build printed
the delegate, struct and array identities and reached TestArrayInitialize.

## Array initializers and event delegates

Microsoft's [UsageBasedMetadataManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs#L296-L328)
roots the default constructor of a reflectable array's value-type element
and the Invoke method of a reflectable delegate.

An erased System.Array receiver needs the element constructor's invocation
row even if the constructor already has a body. WindAOT now retains that
row when an array layout is available. The usage profile also applies
member selection to application constructors, keeping reached bodies and
explicitly selected members. An unrelated struct's Type alone cannot make
its constructor visible. For a selected event, the compiler resolves the
handler type before freezing the member tables so that Invoke remains
visible through EventInfo.EventHandlerType.

[RuntimeMemberDependencies](../../RuntimeMemberDependencies/Program.cs)
checks empty and nonempty arrays, the Invoke signature of an event's
closed generic delegate and the absence of an unrelated constructor.
Both SDK profiles and all four WindAOT profile and GC combinations
returned 100. The diagnostics still report the indirect Type lookups as
unrecognized. These dependencies come from the array and event, without
inferring a precise value for the helper's Type parameter.

## Windows x64 entry points after the fixes

These are incremental MSVC builds using the runner's original Release IL,
the locked source pack, `--reflection-discovery retained` and the profile
shown below. The tests ran as native executables with
`DN2CPP_GC_INCREMENTAL` set to 0 and 1. The same CMake build directory
was reused for successive exports. The two roots binaries were tested
before narrowing the array dependency. Re-exporting with the narrower
rule reproduced their C++ sources and headers byte for byte. The usage
binary was rebuilt after the additional constructor selection change.

| Project | Profile | GC 0 | GC 1 | Native executable SHA-256 |
| --- | --- | ---: | ---: | --- |
| AttributeTrimming | roots | 100 | 100 | `ecc7d301f59180359b60470962623b7afc6c8a8ee8a77fed6c9c0ec7036c9acf` |
| Reflection | roots | 100 | 100 | `e589a12c32c50faaf1890b6614186850cf86de097fe9d1d31fdd07f295caf0a2` |
| Reflection_FromUsage | usage | 100 | 100 | `f759d3020804fad05384b821ffc35119208e86e92f32144f58ef56f6676ab03d` |

The untrimmed CoreCLR controls threw at the method attribute check,
TestSimpleDelegateTargets and TestFieldMetadata respectively. The SDK
NativeAOT controls at the top of this report supply the comparison for
trimmed metadata. WindAOT still reported 116 unrecognized reflection
sites for Reflection and 114 for Reflection_FromUsage. The tests cover
only the paths exercised by those programs.

Three additional usage regressions returned 100 in both GC modes after
the constructor filter changed. They cover [named calls](../../NamedInvocation/Program.cs),
[uninitialized allocation](../../NecessaryAllocation/Program.cs) and
[generic activation](../../ProjectedActivation/Program.cs).
