# Windows x64 reachability checks

The complete [DeadCodeElimination.cs](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/TrimmingBehaviors/DeadCodeElimination.cs)
at SHA-256 `9cce38fd2085e6ba68030a76698e678d7d92c360ba8e101b83ba2915bc46e221`
runs separately with a one-line driver, `return DeadCodeElimination.Run();`.
The project uses net11.0 Release, assembly name TrimmingBehaviors, unsafe code,
preview language features, aggressive trimming, unmanaged exports and disabled
NullabilityInfoContext support. The SDK NativeAOT 11.0.1 control returned
100. CoreCLR saw the untrimmed nested type in SanityTest. Use the same
WindAOT options as the original TrimmingBehaviors project, including
`--reflection-discovery retained --reflection-members roots`, plus
`--stack-trace-line-numbers` with its matching PDB to identify the first
unmet assertion. This file is one of the six upstream entry points.

## Instance methods

The upstream [tentative instance method node](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/TentativeInstanceMethodNode.cs)
links a callable body to construction of its receiver type.
[MethodExtensions](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/MethodExtensions.cs#L146-L156)
excludes value types, interfaces and shared generic methods.

For ordinary application reference classes in roots and usage modes, a
nonvirtual callvirt uses the existing allocation and dispatch graph. Its body
becomes reachable when a compatible receiver is allocated. Virtual calls use
the actual slot implementation. Direct calls, explicit roots and address
loads still have independent edges. For an unallocated receiver the native
call site evaluates its arguments before throwing NullReferenceException.

The [ConditionalReceivers](../../ConditionalReceivers/Program.cs) control
checks receiver and argument side effects in order, an inherited body,
an override, a reflected constructor and the absence of a nested type used
only inside an unreachable method. CoreCLR returned 5 at the last check.
SDK NativeAOT and WindAOT returned 100. The latter was repeated with
`DN2CPP_GC_INCREMENTAL=0` and `=1`.

The unchanged original driver previously failed in
`TestInstanceMethodOptimization` at line 136. It now runs through
`TestUnusedDefaultInterfaceMethod` and reaches the constant-returning helper
tests at line 335. Both GC modes reached the same assertion.
The same compiler ran the original DynamicGenerics (77/77) and UnitTests
(9/9) with the SDK's sequence of test names and exit 100 in all three runs.

## Constant results on normal return

The [NativeAOT substitution provider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs#L677-L828)
can prune an edge when a helper always returns the same scalar. The helper
can still throw. WindAOT leaves the producers in place and folds only the
branch. The bounded analysis accepts direct application definitions with a
bool, int, uint or local int-backed enum result. It skips EH, virtual dispatch,
open owners, no-inline and no-optimization bodies. A constrained static
interface call can dispatch to a different implementation even with IL
`call`. Assuming the slot's default body initially regressed the original
`Test110932Regression` at line 99. Both the call analysis and the fast path
for nullary substitutions now exclude this case.

[BranchConstants](../../BranchConstants/Program.cs) exercises both static
interface outcomes, a throwing receiver, field writes, finally, a comparison
with an argument-consuming helper, nested calls, a no-inline guard and
three type-retention checks. SDK NativeAOT and WindAOT (default and both GC
modes) returned 100. CoreCLR returned 5 at the first negative metadata
check. The unchanged DeadCodeElimination driver then passed its first
twelve groups including both inline-helper groups, array elements and
static virtuals. All three WindAOT runs stopped at the `TestTypeIs`
`Canary1` check at line 498.

## Conditional instance tests

The [ILC pattern analyzer](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/IsInstCheckPatternAnalyzer.cs)
and [construction checks](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs#L1081-L1114)
guide the `isinst` optimization. An ordinary local class test in a
nongeneric method observes its receiver family. If a later allocation or
reflection demand makes the successful arm possible, the first such
receiver invalidates the cached verdict and queues a fresh scan. The
producer and its side effects remain live. Arrays, interfaces, generic
definitions and value types take the normal path.

[ConditionalTypeTests](../../ConditionalTypeTests/Program.cs) checks a
derived receiver created by a separate factory, an activated class, a
construction later in the same method, throwing input, side effects and
an unreachable nested type. CoreCLR returned 6 at the metadata check.
SDK NativeAOT and WindAOT returned 100, including both WindAOT GC modes.
The original driver passed `TestTypeIs` and reached the `Never` metadata
check in `TestTypeEquals` at line 554 in all three native runs.

## Type equality and metadata

The Microsoft scanner separates
[a necessary comparison handle](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L1308-L1349)
from [the dependencies of the equality branch](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L1172-L1200).
WindAOT uses its imported TypeEqualityPatternAnalyzer for ordinary local
class definitions. A comparison still uses the class's unique Type object.
The immediate GetTypeFromHandle adds no public name by itself. A later
allocation, type token, reflected member or decoded attribute can restore
the conditional body. A local type named in another declaration's base,
enclosing type, constraint or metadata signature conservatively retains
the original path. This avoids making late member emission responsible
for discovering new executable code.

[TypeComparisonRoots](../../TypeComparisonRoots/Program.cs) found two
distinct problems during development. The initial implementation still
listed the comparison operand (exit 18). Suppressing this alone lost a
reflected FieldType (exit 13). With the signature guard the positive
attribute, field, base, named lookup, construction and late typeof checks
all passed, as did the null receiver, side-effect count and two negative
metadata checks. SDK NativeAOT and WindAOT returned 100, including GC0
and GC1. CoreCLR retained the comparison operand and returned 18.

The entire TrimmingBehaviors project reached **5/6** with both Dataflow
and the four other non-DCE entries passing. After the two equality groups
the next assertion was `TestTypeIsEnum` at line 709, exit 1 in all three
runs. This run mapped `--preinitstatics` explicitly to match
[optimized single-file ILC](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler/Program.cs#L482-L488).

## Shared generic guards

Microsoft's [type predicate expansion](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs#L976-L1014)
uses facts available about a type at the branch. In WindAOT a shared
reference argument can never be an enum. A shared integer can also be
an enum with that underlying type, so the enum test stays dynamic.
Equality with a type outside the entire sharing group is always false.
A completely elided handle conversion no longer registers a reflection
use in the roots and usage policies.

The extended TypeComparisonRoots exercise checks both orders of equality,
the same underlying integer as an enum, strings, arrays and objects.
CoreCLR saw the unused enum branch type (21). Before the disjointness
check WindAOT still exposed the unrelated struct (22). SDK NativeAOT and
the revised WindAOT returned 100, including both explicit GC modes for
WindAOT. TypeGuards, SharedTypeQueries, DeadExceptionRegions,
ReflectionBaseMethods and DeclaredOverrides matched the managed runs
twice each. The original TrimmingBehaviors driver passed the IsEnum,
IsValueType and generic guard tests and next failed in
`TestUnmodifiableStaticFieldOptimization` at line 823. The aggregate
remained 5/6, exit 1 in all three WindAOT processes.

## Fields assigned only during initialization

The Microsoft [scanner](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L1414-L1435)
and [reflected field dependency](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/ReflectedFieldNode.cs#L41-L50)
feed [ScannedReadOnlyPolicy](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/ILScanner.cs#L990-L1018).
TypePreinit checks this policy for [reads of another class's statics](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs#L437-L460)
and [reference slots in an initial object](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs#L654-L690).

WindAOT can see a read before discovering a writer. With explicit
`--preinitstatics` and aggressive roots-only member trimming, a plan
therefore tracks each tentative local field and propagates it to
consumers. A later store, address escape or reflection dependency
restores the affected constructors together. The new cases cover scalar
static reads, ordinary nonvirtual helpers on an exact non-null receiver
and zero reference slots in a newly allocated object. A non-null
reference store or unsupported operation keeps runtime initialization.

[ReadOnlyInstances](../../ReadOnlyInstances/Program.cs) returned 7 on
CoreCLR and the initial WindAOT run. Accepting the first stable field
moved the result to 8. C# had put NullableAttribute on the second
static field. Recognizing that framework annotation gave 100 on SDK
NativeAOT and on WindAOT with default, GC0 and GC1. The test checks
object identity, a get-only property, an ordinary write, reflection and
an init setter. The two deliberately trim-unsafe reflection sites
still produce diagnostics. StaticInitializers also returned 100 with
both roots and usage policies in all three WindAOT modes, on SDK
NativeAOT, and on CoreCLR with its `lazy` argument.

The original project passed the static field test, then all five
instance checks. It next exposed an unrelated delegate target at
`TestGetMethodOptimization` line 971 (5/6, exit 1 in all three runs).

### Static aliases

The [static dependency probe](../../ReadOnlyDependencies/Program.cs)
uses the same flags. Its trim-unsafe lookup and allocation are separate
calls, like the original driver. Placing the allocation at the lookup
site let WindAOT resolve the concrete receiver and created a new
allocation root (`ApplyConstruct` in the closure trace). The independent
SDK still discarded that allocation. This difference remains for the
direct pattern.

With a writable field accessed through UnsafeAccessor, the final probe
initially failed at export. Microsoft [validates the accessor](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/IL/UnsafeAccessors.cs#L119-L147)
and [takes the static field address](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/TypeSystem/IL/UnsafeAccessors.cs#L778-L786).
Re-exporting the same managed DLL
(`660f69e7610fbbe7fde42bd1bcf43021e19ee87585c495e8d97c0442a2a89bb3`)
with `8cae8f71` preserved the runtime guards on all five dependent
constructors, including the transitive consumer. The stable expression
was emitted as 21. CoreCLR returned 6 at the trim check. SDK NativeAOT
and WindAOT returned 100 with the original assertions, including GC0
and GC1 for WindAOT.

[StaticFieldAccessors](../../StaticFieldAccessors/Program.cs) returned
100 on all three engines. The existing Accessors program returned 0
with 36 identical lines. Five invalid signatures were rejected at
export. SDK NativeAOT reports those errors at runtime (three missing
fields and two invalid signatures). Exception timing remains different.

## Delegate method rows

Microsoft [identifies the receiver of Delegate.Method and GetMethodInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs#L355-L385)
and [makes the corresponding delegate targets reflectable](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/UsageBasedMetadataManager.cs#L580-L629).
WindAOT still emits the callable identities used for equality and
invocation. Under aggressive roots-only trimming it joins the delegate
types bound to each identity to the reads of those types. The extension
method contributes its caller's argument. An unknown receiver retains
the conservative set. For a generic delegate read inside specialized
generic code the implementation conservatively includes the definition.

With the same Release x64 settings as the field tests,
[DelegateMethodRoots](../../DelegateMethodRoots/Program.cs) initially
returned 9 because a second delegate type made its target visible.
A check for a second instantiation of an open delegate exposed the
opposite error (13). After both changes the two uninspected delegate
types and a distinct closed value-type instantiation lacked method
rows, while the six expected targets remained. Both delegate equality
and invocation were exercised. CoreCLR returned 9. SDK NativeAOT and
WindAOT returned 100. [DelegateMethodUnknown](../../DelegateMethodUnknown/Program.cs)
passed with 100 on all three engines. The WindAOT results include both
GC modes.

In the original project the target rows for methods 1, 3 and 5
remained and the rows for 2 and 4 disappeared. All five delegate
checks executed successfully. The next failure was the closed generic
comparison in `TestTypeOfCodegenBranchElimination` line 1068,
exit 1 and 5/6 in each WindAOT process.

## Closed generic receiver tests

[CorInfoImpl.CanNeverHaveInstanceOfSubclassOf](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.RyuJit/JitInterface/CorInfoImpl.RyuJit.cs#L2282-L2301)
checks both the constructed type and its canonical template.
[SubstitutedILProvider](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/SubstitutedILProvider.cs#L1043-L1115)
also accounts for metadata-only equality and special casting rules.

WindAOT limits this proof to closed application classes in ordinary
non-generic callers, under aggressive console trimming. The recognized
expressions are a direct `Object.GetType() == typeof(G<T>)` and a
boolean `isinst`. The operand executes, including any null check.
An allocation in the definition family, a derived receiver or a
runtime template can reactivate the test. A layout interned to check
the operand alone no longer publishes an open generic definition.

[GenericTypeTests](../../GenericTypeTests/Program.cs) initially returned
6 on WindAOT. Pruning the true branches alone left the unused definition
visible (8). After separating the layout seed it returned 100. The
extended probe also exercises a reflected derived class, uninitialized
allocation, metadata equality and producer side effects. SDK NativeAOT
and WindAOT x64 returned 100, CoreCLR returned 6 with untrimmed metadata.
The SDK reported IL3050, IL2070 and IL2067 for the intentional dynamic
lookups. WindAOT reported two unrecognized reflection sites.

The original project passed the closed comparison, cast, dynamic template,
dynamic interface and invisible generic checks. It next failed on
`InvisibleType1` at line 1179 in `TestTypeHandlesInGenericDictionaries`,
exit 1 and 5/6. All reported WindAOT results include default, stop-the-world
and incremental GC runs.

## Type handles in method dictionaries

The NativeAOT [casting importer](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L314-L326)
requests a casting handle. A [generic lookup](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Compilation.cs#L405-L417)
can use a necessary type handle, as can an
[equality operand](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/ILImporter.Scanner.cs#L1308-L1351).
WindAOT now supplies the existing application class handle for bare
method arguments used solely by these tests. A metadata use of the same
token keeps the normal lookup. This preserves the actual cast, equality
and null behavior in specialized bodies and shared method dictionaries.

[GenericArgumentHandles](../../GenericArgumentHandles/Program.cs)
exercises two argument sets, inheritance, a later allocation and a
mixed-use token read through `Type.Name`. The standalone cast shared
one body across three instantiations. CoreCLR and the old WindAOT
compiler returned 8. SDK NativeAOT and the updated WindAOT compiler
returned 100. The original project passed both invisible argument
checks and continued to `TestMetadataMethodTables` line 1238 (exit 1,
5/6). The WindAOT results include all three GC settings.

## Metadata and uninitialized allocation

[RuntimeHelpers.GetUninitializedObject](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Runtime/CompilerServices/RuntimeHelpers.NativeAot.cs#L282-L358)
asks for constructor metadata so its method table is safe to allocate.
[MetadataEETypeNode](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/DependencyAnalysis/MetadataEETypeNode.cs#L42-L59)
also treats visible value types, delegates and arrays as constructed.
WindAOT can infer the identity of an ordinary class from a static helper
returning `typeof(T)`. When that return has no constructor annotation,
the inferred identity alone no longer roots its constructors or an
allocation. Direct tokens, annotated returns, value types and independent
construction still enable their respective allocations.

[MetadataOnlyAllocation](../../MetadataOnlyAllocation/Program.cs)
returned 6 on CoreCLR and the old WindAOT compiler. SDK NativeAOT
returned 100 with IL2072 warnings. WindAOT returned 100 with both
`roots` and `usage`, reporting four unrecognized reflection sites.
[NecessaryAllocation](../../NecessaryAllocation/Program.cs) also passed
on SDK NativeAOT and WindAOT. All WindAOT checks used default GC and
both explicit modes.

The original managed assembly at SHA-256
`d01f31b843ee90d2c37da271fb6fc27a4763f624167b71d22ed1dff9aec52e1f`
now runs through both unallocated class cases, both value type cases
and the subsequent interop type map checks. All six original entry
points passed in each WindAOT process with exit 100. The export reported
36 unrecognized reflection sites, including 4 in framework code.
