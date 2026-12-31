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

## Stack metadata regression checks

Each of the eight focused projects above returned 100 again in separate
processes with `DN2CPP_GC_INCREMENTAL=0` and `1`. These reruns used the
individual stage binaries. `DN2CPP_GC_STATS=1` confirmed the collector
mode. With `--stack-trace-line-numbers` enabled,
[StackTracePolicy](../../StackTracePolicy/Program.cs) also passed all 19
checks with stack traces enabled and all 16 with them disabled, in both
collector modes. The disabled CoreCLR control still exposed the current
trace, as in the [earlier controls](progress.md).

The original [StackTraceMetadata](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/StackTraceMetadata/StackTraceMetadata.cs)
checks both frame names and boxed delegates. Its unrecognized
`GetMethodSecretly` lookup must not acquire reflection metadata from
the diagnostic name. NativeAOT's [DiagnosticMethodInfo.Create](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Diagnostics/DiagnosticMethodInfo.NativeAot.cs)
uses stack trace callbacks for a frame. [Delegate.GetDiagnosticMethodInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Delegate.cs#L262-L310)
also consults the callbacks for a closed delegate after resolving its
target address. The regular CoreCLR build threw at line 106 when
reflection found the first such method.

The [Windows runner](../windows.py) built both original projects into
new directories at `66c00bc5` (the merge of `26d2bf9a` and `1927ef19`).
It used `--jobs 1`, `DOTNET_PROCESSOR_COUNT=1`, the locked source pack
and the offline SDK NativeAOT 11.0.1 cache. Both projects use retained
discovery and roots. Neither requests source locations. Both SDK builds
warned IL3050 at BodyFoldingTest.cs line 394. WindAOT still warned about
the opaque name in the regular project.

| Project | Managed SHA-256 | SDK NativeAOT SHA-256 |
| --- | --- | --- |
| StackTraceMetadata | `2641efcdbead731f1d25e8394903e3eb80a874c0f160a34f083113cc1a85d975` | `40d84903934acca1440e79e440abdd25c399bb4eb773f1d94e5384cff634d30c` |
| StackTraceMetadata_Stripped | `25e87b1ac90bd7e4d280ddd170dd8fcf19aea30b52ca8e12d9a9c5455a2b81b5` | `25dabf0c3f42e422136ff0104601f957a0fbd0aae1f66c9d62ba692b2d52108e` |

| Project | CoreCLR | SDK NativeAOT | WindAOT | WindAOT SHA-256 |
| --- | --- | --- | --- | --- |
| StackTraceMetadata | 0xE0434352 | 100 | 100 | `eb682daad2e9ab3174402754e09073376fbf0763053622ae99c089dc2b6d3fb2` |
| StackTraceMetadata_Stripped | 1 | 100 | 100 | `a4dce243377a34483240df6d52270cbb8db3fa167d14476b7176701ecad7f400` |

The runner returned 0 and verified all original inputs after execution.
The same two WindAOT images returned 100 with both collector modes
confirmed. The stripped CoreCLR build printed managed method names.
The stripped SDK executable printed image offsets, and WindAOT reported
the stack trace as unavailable. `dumpbin /exports` found both
`FoldableMethod1` and `FoldableMethod2` in all four native images.
In the stripped WindAOT build these two empty exports shared an address.
The other three images assigned different addresses.

An incremental MSVC build at `6b9cc7e2` (same implementation as
`6fc58c64`) used the same two verified managed images. Both native
programs returned 100 by default and with each collector mode.

## Reflection lookup across helper calls

The [shared trim analysis](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tools/illink/src/ILLink.Shared/TrimAnalysis/HandleCallAction.cs#L611-L647)
treats a known type, name and supported binding flags as a named
lookup. [ProcessGetMethodByName](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tools/illink/src/ILLink.Shared/TrimAnalysis/HandleCallAction.cs#L1643-L1651)
marks every matching method on that hierarchy. The trim analysis does
not filter those roots by the runtime overload's parameter types or
generic arity.

[TestStackTraceHidden](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/UnitTests/StackTraces.cs#L46-L52)
passes both type and name through an unannotated helper. Replaying
the caller's type argument with an unknown name had listed both
hidden methods in the reflection table. The original UnitTests
executable then threw at line 50 although its hidden-frame checks had
passed. After `cedc34c8`, that table contained only
`HiddenMethodWithMetadata`, the explicit dynamic dependency. Both
methods still had diagnostic names and the lookup warning remained.

### Complete UnitTests rerun

WindAOT `8ed1d52f` combined the `6fc58c64` implementation with
`cedc34c8`. The original Windows x64 UnitTests entry point passed **all
nine groups and returned 100**. This includes Generics, Interfaces,
Threading, StackTraces and Ordering in the same process. The same
native executable passed all nine again with `DN2CPP_GC_INCREMENTAL=0`
(9.38 s) and `1` (8.97 s), with each mode confirmed by GC diagnostics.

This incremental Release MSVC build used a fresh runner input set
shared with the failing line 50 run. All pinned source hashes, the
ordinary managed files, PDB and original order file were rechecked.
The SDK NativeAOT control returned 100. The WindAOT export used
`--reflection-discovery retained --reflection-members roots`,
`--stack-trace-line-numbers` and `--order` with the project's order.txt.
It reported 59 unresolved reflection sites, including the opaque helper.

| Verified artifact | SHA-256 |
| --- | --- |
| Managed UnitTests.dll | `6cac66952515992989f15c206c823faf424f4cf64d8221ee3c49a149b746c9ab` |
| Original order.txt | `4ef61b897f99b3edebad52394209efa3294c1e01d5e5a9d98c0ba06daecaf350` |
| Locked runtime manifest | `e842fb7a55cf9ae41a8b322c78dd567833495b433fba36f393703664048a0f2c` |
| SDK NativeAOT control | `fe6059ffe4e6a568e34c92e19cd267b924afad026e0612e548d193261640fcd2` |
| WindAOT native image | `0ed9f1cdf79338817163c484ce11c765e7bee7b0536d8d1458ecde0619afa394` |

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
