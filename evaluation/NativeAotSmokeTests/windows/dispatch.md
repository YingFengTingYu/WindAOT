# Windows x64 UnitTests dispatch checks

The original `UnitTests/UnitTests` source is from dotnet/runtime
`ee358105ac01d75539f3b08a5afd8230664af4ff`. The [Windows runner](README.md)
verified the input files and published the SDK 11.0.101 NativeAOT control
with runtime 11.0.1. All nine groups succeeded and the control returned 100.
The ordinary CoreCLR apphost returned 1. Its Generics failure was in
`TestSimpleGenericRecursion`, where the test expects an AOT import failure.

WindAOT used the same runner's ordinary Release IL, the locked win-x64
source pack, `--reflection-discovery retained --reflection-members roots`,
MSVC and CMake Release. Incremental builds reused the native runtime.
Each original run used the unmodified Main and original group order.

* Managed UnitTests.dll SHA-256 was `fb57cdcc67a5e27a3d1349e1569c3808e775504f2735e6f1c4c217fe6d263544`.
* SDK UnitTests.exe SHA-256 was `5905deb454cee93c76ca3114ce72ea388e14886542a559173956a5c21d01e72d`.

## Mapping methods to a constructed type

[RuntimeTypeInfo.GetMember](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeTypeInfo.GetMember.cs)
searches for the same definition on the receiver and its bases.
[UsageBasedMetadataManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs)
connects the reflectability of constructed methods to their definitions.
WindAOT now tracks mapped methods by MethodDef and owner. A subsequent
`MakeGenericMethod` can supply fresh method arguments. Unknown writes to
mutable caches still produce trimming diagnostics.

[MappedMethods](../../MappedMethods/Program.cs) returned 100 under CoreCLR,
SDK NativeAOT and WindAOT. It covers a cached open type, synchronized
static invocation, a generic method definition, colliding inherited
overloads after substitution and an unrelated member. The original
`Generics.Run` passed both `TestSynchronizedMethods` invocations and
progressed through the dynamic invoke stubs to `TestImportFailure`.
Interfaces still failed at the default variant test. The worker assertion
in `RunMoreThanMaxJobsMakesOneJobWaitForStarvationDetection` terminated
the process with `0xC0000409`.

## Instance interface dispatch

[DispatchResolve](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime.Base/src/System/Runtime/DispatchResolve.cs)
looks for class implementations before default bodies. It considers an
exact and then a variant mapping at each class level. WindAOT now keeps
the mapping level when resolving a slot, with the same interface order
used by static dispatch. A more derived variant class mapping takes
precedence over an inherited exact mapping.

The pinned `Interfaces.Run` completed successfully, including the dynamic
cast and static virtual groups. The focused test also exposed a fault in
the generic context of a shared default method on a top-level interface.
[SealedVTableNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/SealedVTableNode.cs)
selects the interface providing the generic context. WindAOT passes that
context through the existing method forwarder. A class base chain cannot
identify which closed interface provides the body.

[VariantInstanceCalls](../../VariantInstanceCalls/Program.cs) returned
100 under CoreCLR, SDK NativeAOT and WindAOT. It covers exact and variant
implementations, class hierarchy order, overloads, delegates, covariance,
default method context and value-type invariance.

## Explicit-layout generic declarations

[MetadataFieldLayoutAlgorithm.ComputeInstanceLayout](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Common/MetadataFieldLayoutAlgorithm.cs)
rejects explicit layout on generic types. SDK NativeAOT diagnosed
`TestImportFailure.DoGenericLookup<__Canon>` as a throwing body.
WindAOT scans live IL operands and their declaring base chains and uses
its existing import failure path, before entering the method's own
exception handlers.

[InvalidGenericLayout](../../InvalidGenericLayout/Program.cs) returned
100 under CoreCLR, SDK NativeAOT and WindAOT. It tests direct construction,
an inherited invalid layout, independently closed generic callers, a
type token, a static call, absence of side effects and a valid explicit
layout. The original `Generics.Run` passed `TestImportFailure`, the
recursion cases and `Test105880Regression`, then failed at
`Test130028Regression`. The complete Interfaces group still passed.
The same Threading worker assertion terminated the process.

## Array component sizes

[CompilerTypeSystemContext.Validation](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/CompilerTypeSystemContext.Validation.cs)
rejects array components larger than 65,535 bytes. For imported array
allocations WindAOT now checks the target C++ struct layout at method
entry, ahead of user code and exception handlers. This covers vector
and rectangular allocations with a known storage type. Dynamic array
creation through the runtime type loader is outside this check.

[ArrayElementSize](../../ArrayElementSize/Program.cs) returned 100 under
CoreCLR, SDK NativeAOT and WindAOT on x64. It covers the size boundary,
zero length, rectangular arrays and reflected generic invocation.
The original `Generics.Run` passed `Test130028Regression` and then
reported an unavailable closed generic in `TestInterfaceGenericCornerCase`
when a helper received the type argument for `MakeGenericType`.
Interfaces still passed and the Threading worker assertion still fired.

## Hidden stack frames

[StackTraceEmissionPolicy](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/StackTraceEmissionPolicy.cs)
recognizes the attribute on a method or its declaring type.
[StackFrame.NativeAot](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Diagnostics/StackFrame.NativeAot.cs)
applies the hidden flag when appending a frame to a formatted trace.
WindAOT now preserves hidden frames in frame counts, skip operations and
individual frame strings. Native PC lookup also preserves the names
of compiled methods omitted from a partially retained reflection table.

[TraceVisibility](../../TraceVisibility/Program.cs) returned 100 under
CoreCLR, SDK NativeAOT and WindAOT. With `-p:DefineConstants=EXCEPTION_ONLY`
it also returned 100 under CoreCLR and WindAOT, exercising the native
PC path without shadow frames. With changes through `eb0a1f10`, the
original test completed `TestStackTraceHidden` and reached the line-number
test. All nine groups ran and the program returned 1. Generics and
Interfaces regressed at `Test99198Regression` and `TestRuntime109496Regression`
respectively. Ordering also failed. Both threading groups passed.

## Runtime handles and closed generic owners

[StandardCanonicalizationAlgorithm](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Canon/StandardCanonicalizationAlgorithm.cs)
recursively canonicalizes the reference arguments of constructed value
types. A value returned by a helper can therefore reuse an independently
retained instantiation with the same canonical shape. Scalar value types
must still match exactly. When a mapped member selects an owner discovered
later, that owner also needs its reflection table.

[TypeMetadataNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/TypeMetadataNode.cs)
retains runtime handles for dynamic interface implementations that are
only exposed by metadata. WindAOT now recognizes the CoreLib marker on
an interface in a retained custom attribute and discovers its dispatch
targets before emitting the attribute factory.

[SharedShapeHandles](../../SharedShapeHandles/Program.cs) returned 100 under
CoreCLR, SDK NativeAOT and WindAOT. [TypeHandleVisibility](../../TypeHandleVisibility/Program.cs)
still returned 100 with WindAOT roots. CoreCLR exposes the declaring type
handle and fails that AOT-specific check. The original Interfaces group
passed. Generics passed `Test99198Regression`, `TestInterfaceGenericCornerCase`
and `Test115442Regression`, then failed to bind a parameter array in
`TestInvokeMemberCornerCaseInGenerics`.

## Stack source locations

The Windows runner maps the original project's
`StackTraceLineNumberSupport=true` to `--stack-trace-line-numbers`.
This opt-in embeds source paths and line numbers in C++ and the native
image. Use a managed build with path mapping if local file names are
sensitive. WindAOT matches the original app and reference PEs to adjacent
or embedded portable PDBs and maps MethodDef tokens across ILDiet.
Removed methods, replacement stubs and incompatible IL offsets are skipped.
The feature does not read framework PDBs or Windows native PDBs.

[PortablePdbSymbolReader](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/Ecma/SymbolReader/PortablePdbSymbolReader.cs)
uses visible sequence points. [StackTraceMetadata](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.StackTraceMetadata/src/Internal/StackTraceMetadata/StackTraceMetadata.cs)
resolves file and line only on request. WindAOT saves an immutable
location pointer with the method identity on the shadow stack and in
the captured exception trace. Native offsets and columns remain unavailable.

[TraceLocations](../../TraceLocations/Program.cs) returned 100 on
CoreCLR, SDK NativeAOT and WindAOT. The focused project disables C#
optimization because the two Microsoft controls associated adjacent
captures with different neighboring lines when optimized. The original
UnitTests Release IL stayed unchanged. WindAOT also returned 100 with
an embedded PDB, with a mismatched PDB and with line numbers off. The
last two runs used the test's no-symbols mode. The generated C++ in both
omitted the mapped source names. TraceVisibility still returned 100
with line numbers on.

In UnitTests both the hidden-frame and direct file/line checks passed.
The invocation through an opaque helper then reported a retained
MethodInfo without a body at `StackTraces.cs` line 124.

## Named reflection and parameter arrays

[ReflectionInvokeMapNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ReflectionInvokeMapNode.cs)
records the entry point for an invokable reflected method. Under
`--reflection-members roots` or `usage`, a recognized named `GetMethod`
on an application type can retain a concrete method body even when the
eventual invocation crosses an opaque helper. ILDiet uses the same policy
before the compiler consumes its output.

[RuntimeTypeInfo.InvokeMember](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeTypeInfo.InvokeMember.cs)
filters candidates by argument count before [DefaultBinder](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/DefaultBinder.cs)
selects the overload and builds an expanded parameter array. WindAOT now
shares those steps with constructor binding. A named `InvokeMember` on a
known generic definition with an unknown argument considers existing
concrete instantiations. Unknown inputs still produce trimming warnings.

[NamedInvocation](../../NamedInvocation/Program.cs) returned 100 on CoreCLR,
SDK NativeAOT and WindAOT. It exercises an opaque helper, a generic
receiver, zero or multiple trailing elements, an explicit array, a
competing scalar overload, an optional parameter and an incompatible
element.

With source lines on, the original UnitTests entry point passed eight of
nine groups. Generics completed through `TestFunctionPointerLoading`,
Interfaces and StackTraces both passed, and the only remaining failure
was `Ordering.Run` throwing `System.Exception: 0` at Ordering.cs line 32.
The original process returned 1.

## Method order

The original project supplies `IlcOrderFile`. The Windows runner now
checks this input against the pinned archive, passes it to `--order`
and verifies its SHA-256 in `windaot.json`. The implementation follows
[FileLayoutOptimizer](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.ReadyToRun/Compiler/FileLayoutOptimizer.cs#L209-L235)
for exact line matching, unknown symbols and duplicate entries.
[NativeAotNameMangler](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/NativeAotNameMangler.cs)
assigns collision suffixes before unreachable methods disappear. WindAOT
uses the original MethodDef map when ILDiet rewrites a module. Listed
non-generic application methods use numbered COFF text subsections, so
the linker orders them across translation units. Ordering does not add
roots. Generic instantiations, framework code, synthetic entry points
and code folded by the linker are outside this mapping.

[MethodOrdering](../../MethodOrdering/Program.cs) checks five real function
pointers, including overloaded methods on a nested type and a non-ASCII
name. Its [order file](../../MethodOrdering/order.txt) includes an unused
symbol, a repeated symbol and a line with leading whitespace. SDK NativeAOT
11.0.1 and MSVC WindAOT x64 returned 100. Both explicit GC modes repeated
the result. The ordinary CoreCLR run threw at address comparison 3.
Missing input, a duplicate option and a non-Windows target each gave CLI
exit 2. The probe used `--order evaluation/MethodOrdering/order.txt`
without requesting a line table.
