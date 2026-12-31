# Static initialization on Windows x64

The unchanged [Preinitialization project](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/Preinitialization/Preinitialization.csproj)
requests `--preinitstatics` and `IlcTrimMetadata=false`. The Windows runner now passes that explicit ILC
request to WindAOT and checks the exported `preinitializeStatics` setting. The CLI option defaults to off.
It does not infer NativeAOT's optimization defaults or map unrelated ILC switches.

## Policy

* [PreinitializationManager](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/PreinitializationManager.cs)
  distinguishes static data, eager constructors and lazy constructors.
  [TypePreinit](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs)
  interprets IL with a budget and can reject an entire attempt. WindAOT reuses its bounded constant
  evaluator for supported application types on the console backend. It never loads the application into
  the compiler process. Unsupported instructions, finally regions, thread-static accesses, writes to
  another type and annotated fields leave the complete initializer on the normal lazy path.
* Integer computation, same-type static helpers, direct finite floating-point stores and interned string
  literals are supported. The generated image contains final scalar values. String references are fixed
  up from the ordinary literal pool before module initializers. Successful interpretation removes the
  first-use trigger and no longer requests a runtime body. An independent reflection root can still
  retain a declaration. In particular, [ReflectionMarker.MarkStaticConstructor](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/ReflectionMarker.cs)
  explains why an explicit `RuntimeHelpers.RunClassConstructor` can make the constructor visible even
  when ILC's verbose output confirms preinitialization.
* [InstructionSetHelpers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/InstructionSetHelpers.cs)
  selects x86-64-v2 by default and leaves AVX outside the optimistic set. WindAOT can run on older
  processors and honors `DN2CPP_CPU_FEATURES`. For direct stores of the baseline and AVX family
  `IsSupported` getters it emits a fixup using the same CPU token as a normal call after target-side CPU
  detection. Other getters, including opportunistic X86Serialize, remain lazy. No host CPU capability
  or new minimum instruction set is encoded in the exported project.

## Initial scalar and string support

The [Windows runner](README.md#reproduce) used the locked source-built CoreLib 11.0.1 win-x64,
MSVC, Release and two jobs on top of `4a4e63f4`. Both controls and the full run used
`--project Preinitialization/Preinitialization`. The original sources verified unchanged.
The managed DLL SHA-256 was `6460d99470fa8d171016625dd1a99f460254d8b21c4a9ea8f857dfa23f698c3b`.

| Entry point | Observed result |
| --- | --- |
| SDK NativeAOT 11.0.1 | 100 |
| CoreCLR | First preinitialization assertion at line 108 |
| WindAOT with explicit preinitialization | 0xC0000409 at line 209, TestPointers. Hardware intrinsics, string identity, exception and thread-static cases completed. |
| Same executable with `DN2CPP_CPU_FEATURES=none` | Same line 209 failure |

The independent [StaticInitializers probe](../../StaticInitializers/Program.cs) checks signed widths,
floating-point negative zero, string identity, a helper loop, reflection reads, explicit class
initialization, CPU masking and lazy fallbacks. Build Release and publish a separate win-x64 SDK
control with `-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1`. Export the managed DLL with
`--reflection-discovery retained --reflection-members usage`, with and without `--preinitstatics`.
Run CoreCLR and the default WindAOT build with the argument `lazy`. Run SDK NativeAOT and the
opt-in WindAOT build with no arguments. All four returned 100. Both WindAOT builds also returned
100 under `DN2CPP_CPU_FEATURES=none`. Incremental native builds reused the identical runtime source tree
after comparing the exported native file digests.

## Native pointers and primitive arrays

The next change after `da82530b` evaluates direct integer-to-native conversions, pointer arguments
and returns, and bounded single-dimensional arrays of integers or primitive pointers. As in
`TypePreinit`, a negative length, more than 8192 elements, a bad index or an unsupported operation
rejects the whole initializer. Allocation is charged against the shared work budget. The target C++
compiler supplies the native width. The startup code copies the image data to ordinary mutable GC
arrays and sets each reference through the write barrier, preserving both distinct objects and aliases.
This does not implement NativeAOT's frozen object heap.

Re-exporting the same upstream DLL on Windows x64 advanced through `TestPointers` and `TestConstants`
to the first failed assertion at `TestArray` line 283 (0xC0000409), with either default CPU detection
or all CPU features masked. The expanded independent probe checks signed pointer conversion,
pointer-array type identity, mutable aliases, distinct arrays, packed sub-word storage and a failing
initializer that must throw on first access. All four configurations above returned 100 again,
including both masked WindAOT runs. The original project still fails. No later assertions are counted.

The opt-in probe at `9c137941` was also exported with `--target x86`, the locked win-x86 CoreLib
and the x86 MSVC tools. The native PE machine field was 0x14c. Both normal and masked runs returned
100, including the negative integer to native pointer conversion. The x86 check covers this stage only.

## RVA data and arrays of value types

The evaluator now recognizes the CoreLib `RuntimeHelpers.InitializeArray` call with a static RVA
field and an exact payload size. Loads use the IL operation's sign extension and reject bad indices.
Enum storage follows the underlying width. For non-generic structs the evaluator admits only
sequential layouts with ordinary integer fields. A load snapshots the local, so later writes or
`initobj` cannot change previously stored elements. Struct data is copied using the target's layout.
Explicit, automatic, inline and GC-containing layouts remain on the lazy path.

The probe now includes a packed Int16 blob, a signed short enum, two records that reuse the same local,
array type identity and repeated `RuntimeHelpers.RunClassConstructor` calls. It returned 100 on
CoreCLR, SDK NativeAOT and both x64 WindAOT modes, including the masked runs. The original DLL
completed `TestArray`, the out-of-range case and the multidimensional array check before failing
at `TestSimpleObject` line 352 (0xC0000409) under both CPU configurations.

## Plain object identity

The evaluator recognizes the parameterless constructor on the runtime's `System.Object` using
the owner and complete signature. Each allocation is distinct and aliases share a single GC object.
The original project now passed the plain object, finalizable object, cross-type store and cycle checks
on Windows x64. The next failed assertion was `TestReferenceTypeAllocation` at line 435 (0xC0000409)
in both normal and masked runs. The independent probe checks allocation identity, equality computed
inside the initializer, type identity and lazy initialization of a finalizable class. It returned
100 in all four configurations and in both masked WindAOT runs.

## Numeric reference types

For direct subclasses of `System.Object`, the same interpreter can execute a local instance
constructor with primitive numeric parameters and fields. It requires a direct base constructor
call, retains the allocated type's interface and virtual dispatch dependencies, and emits data
for a normal GC object. Finalizers, mutable reference fields, nested allocations, external calls,
class initializers and static field effects in the constructor fall back to runtime execution.

The independent probe covers interface calls, a mutable alias, two distinct instances with identical
contents, floating-point negative zero, reference storage and an externally visible increment.
It returned 100 for CoreCLR, SDK NativeAOT and the x64 WindAOT builds with and without the option,
including CPU masking. The upstream project completed `TestReferenceTypeAllocation` and
`TestReferenceTypeWithGCPointerAllocation` and then failed in `TestRelationalOperators` at line 511
(0xC0000409) in both CPU configurations.

## Comparisons and non-throwing paths

Finite single- and double-precision values now participate in comparisons, including equality of
negative and positive zero. Unknown operations, non-finite values and floating-point arithmetic fall
back. Following `TypePreinit`, the evaluator can leave a catch-only protected region normally.
It cannot execute a handler. A throwing operation, filter, fault or finally rejects the entire attempt.

After integrating the [generic layout validation](dispatch.md) in `8fb5c7a5`, the same x64 upstream
DLL passed the relational, finally, catch and invalid layout cases in both runs. The first failure
was `TestRefs` at line 642 (0xC0000409). The probe now tests normal and exceptional paths through
a catch and a required finally. All four configurations and both masked runs returned 100.

## Managed references to numeric structs

Static fields with sequential numeric struct types can serve as the backing storage for references
passed to, returned by or aliased inside local helpers. The evaluator checks each address against
the declared struct, and refuses to let a local address escape its frame. It reads and writes numeric
fields by their metadata tokens and admits only matching indirect load and store opcodes. This
also covers auto-property accessors. Generated startup assignments use the target's named fields.

The probe uses two structs, shared references, direct and property writes, and an Int16 increment
through a field address. Both x64 WindAOT modes returned 100 with and without masking, as did
CoreCLR and SDK NativeAOT. The upstream program passed `TestRefs` and failed at `TestDelegate` line
659 (0xC0000409) with both CPU configurations.

## Readonly dependencies

Same-module reads of an ordinary `initonly` static can evaluate its owner's initializer.
The complete dependency graph shares the work and depth bounds. Results remain private to the
attempt until every dependency succeeds. Cycles, mutable fields, foreign addresses and foreign
array or struct contents reject the attempt. A shared object reference keeps its identity.

An initial SDK probe returned 26 because it expected a short-circuit identity expression to fold.
Replaying the SDK response file with `ilc --verbose` showed that `Source` and `Middle` preinitialized
but `DerivedValues` fell back at `bne.un.s`. The pinned `TypePreinit` accepts reference equality
in `ceq` and restricts its two-operand conditional branches to numeric operands. The revised probe
checks both cases, value and object identity, late reads of mutable fields and a two-type cycle.
All four configurations and both masked runs returned 100. The original project still failed at
`TestDelegate` line 659 (0xC0000409) in both CPU modes. Its later dependency cases had not run yet.

## Direct managed delegates

A direct `ldftn` and delegate construction can bind a static method or a nonvirtual method on
a supported numeric instance. This reuses WindAOT's static adapters, method identity table, normal
allocation and GC barriers. An object serving both as a delegate target and a static field keeps
one identity regardless of field declaration order. Taking a method address never executes its body.

The probe compares `Target`, `Method`, equality and calls against delegates created at runtime.
It checks two distinct bindings to one object, a lambda and virtual dispatch on the lazy path.
All four configurations and both masked runs returned 100. The upstream program completed both
delegate tests, including reflection on a private method, and all three intervening readonly
dependency tests. The first failure was `TestDelegateToOtherClass` at line 794 (0xC0000409) with
both CPU configurations.

## Readonly delegates on literal receivers

Binding a public nonvirtual CoreLib object method to a string literal reuses the interned string
and the ordinary callable-body registration path. This matters even if the method has no normal
emitted IL body. A first MSVC build exposed a missing `Object.GetType` declaration. Restoring the
same address registration as `ldftn` fixed it with the same managed DLL. Constructing a numeric
`beforefieldinit` class can also proceed if its instance constructor cannot observe any statics.
An explicit initializer on another class still blocks that construction.

The probe checks the string receiver and return type, shared delegates across classes, and the
timing of a required static constructor. It returned 100 in all four configurations and both masked
runs. The original project passed `TestDelegateToOtherClass`, both loop budget cases and switch
boundaries. The next failure was `TestDrawCircle` at line 924 (0xC0000409) in both CPU modes.

## Arrays in local helpers

The evaluator can pass and return a single-dimensional array of the exact declared element
type, carry primitive vectors in locals and call a local static helper on another type with no
initializer. Helpers on types requiring initialization stay on the runtime path. A probe of an
array filled in a helper loop, alias identity and a required static side effect returned 100
in all four configurations and both masked runs.

The upstream project now passed the computed circle, value duplication, function pointer fallback,
GC interaction, duplicated fields, instance delegates and string cases. Both x64 runs failed at
`TestSharedCode` line 1129 (0xC0000409). The directly instantiated generic type's array reported
generation 0. The original assertion expects `int.MaxValue` for a frozen object.

## Constructor metadata through a Type parameter

After integrating reflection call replay, the unchanged x64 program regressed to line 108.
The initializer body was still absent and its values had been emitted. A compiler trace showed
`ReplayGenericReflectionCalls` calling `NoteListedSiteRows` for the forwarded `Type` parameter.
This added the initializer to the constructor table during a later pass.

[GetConstructorsOnType](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/Common/Compiler/Dataflow/DynamicallyAccessedMembersBinder.cs)
allows an explicit static lookup to select a type initializer. An independent SDK 11.0.1 probe
of three types with the same scalar initializer confirmed the distinction. A direct
`typeof(T).GetConstructor` found it, a helper taking an unannotated `Type` did not (IL2070),
and the same helper found it after an explicit `RunClassConstructor` dependency.

With selective metadata, replay of a constructor lookup through a forwarded parameter no longer
creates an extra metadata root. Direct selections, annotated parameter contracts and invocation
analysis remain independent. The focused test also calls a private instance constructor through
a `NonPublicConstructors` parameter contract and checks its side effect.
The WindAOT diagnostic still reports an unknown alternative for the parameter. The emitted
private constructor and its call both worked. CoreCLR, SDK NativeAOT, WindAOT x64 with the
switch on and off, and WindAOT x86 with it on all returned 100. Both WindAOT CPU modes agreed.
The unchanged application returned to its previous first failure at line 1129 in both x64 runs.

## Writable image arrays

[RhGetGeneration](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime/GCHelpers.cpp)
consults [GCHeap::WhichGeneration](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/gc/interface.cpp#L894)
for the frozen-object distinction. WindAOT now places eligible arrays with no managed element
references in aligned writable image storage. Constants are written in the target layout before
managed startup. Each image registers a sorted table of its exact array object addresses. The
generation query and atomic clone allocation consult these tables. Ordinary allocation does
no table lookup. Heap objects still use the collector's single generation.

The first MSVC build caught an implicit conversion to the runtime's `Dn2CppLength` enum. The
emitter now uses the same explicit conversion as the existing array allocators. The probe checks
generation on packed, integer and struct arrays, independent heap cloning, pinning, fixed-address
writes, locking and weak references through two collections.

The probe returned 100 on CoreCLR, SDK NativeAOT and WindAOT x64 with the switch on and off.
With the switch enabled, x64 and x86 returned 100 in all four combinations of incremental GC
on or off and CPU features detected or masked. An initial incremental x86 link had reused an
older runtime object. After checking both source digests and rebuilding the affected objects,
the x86 PE machine was 0x14c. The upstream first failure was still line 1129 in both x64 runs.

A separate `--custom-native-main shared` x64 probe used an image array containing 100 and 42.
Each `__managed__Main` entry checked generation, clone, alignment, identity and locking across
a collection, then returned the old first element while incrementing it. Loading two DLL copies
and the first DLL again in one process gave 100, 100, 101, 102, 101, 103 in both GC modes.
This exercised repeated entry and independent images. Unloading a live image was not tested.

## Closed generic statics on direct call paths

The NativeAOT preinitialization manager distinguishes concrete types from definitions and
canonical sharing forms. In WindAOT a concrete metadata row can also come from reflection
analysis. A closed generic `beforefieldinit` type with ordinary reference arguments now needs a
static field access on a chain of direct static IL calls from the entry point to be eligible.
Open types, template arguments, constructors already reached for runtime execution and failed
evaluations keep their ordinary behavior. Self-references through a generic field token require
a unique matching field on the exact instantiation. Empty reference arrays have zero GC slots.

A shared body reads its initializer guard from the per-instantiation dictionary. A null guard
indicates that this instantiation is already initialized. Other instantiations retain their own
lazy initialization guards. The probe compares direct access, reflected fields and invoked generic
methods, including element types, object identity, independent mutable statics and a constructor
with a real side effect. CoreCLR, SDK NativeAOT, WindAOT x64 with the option on and off and x86 with
it on all returned 100. The enabled runs passed with both CPU masks and both incremental GC modes.
The original passed `TestSharedCode` and stopped at `TestSpan.StackAlloc` line 1196 (0xC0000409)
in both x64 configurations.

## Local spans

The evaluator models a primitive `Span<T>` as a bounded view over an array or a stack allocation.
The [TypePreinit stack limit](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs#L707)
is 8192 bytes. Stack memory can be bound once, reads require an earlier store and addresses
cannot escape. Local copies and nested slices retain their aliasing. Loads and stores share
the array evaluator's width and signedness checks.

The probe checks stack writes through a slice, a nested slice updating the original character
array and a range error after an earlier static write. The range error retains the complete
initializer and produces `TypeInitializationException` at first use. CoreCLR, SDK NativeAOT,
WindAOT x64 with the switch on and off and WindAOT x86 with it on returned 100. The CPU mask
did not change the results. Both upstream x64 runs passed `TestSpan` and stopped at
`TestReadOnlySpan.SimpleReadOnlySpanAccess` line 1269 (0xC0000409).

## Read-only spans

The evaluator recognizes CoreLib `RuntimeHelpers.CreateSpan<T>` over a bounded primitive RVA
field and `MemoryExtensions.AsSpan(string)` over a literal. It validates the view's element type
and read-only status through local copies and helper returns. A returned span may not point to
stack storage. Both array and span initialization decode CLI data in little-endian order.

The probe reads signed integers through a slice and a non-ASCII UTF-16 character from a literal.
Both the default span and an invalid index retain lazy initializers that throw on first access.
CoreCLR, SDK NativeAOT, WindAOT x64 with the switch on and off and x86 with it on returned 100.
The WindAOT results were unchanged under CPU masking. The original passed `TestReadOnlySpan`
and failed at `TestRvaDataReads.GuidReader` line 1326 (0xC0000409) in both x64 runs.

## Structures loaded from readonly image data

An address of a static init-only RVA field can back a bounded byte span. The evaluator checks
the CoreLib `MemoryMarshal.GetReference` and `Unsafe.As` signatures, the remaining view length
and the exact type requested by `ldobj`. Only padding-free sequential payloads of fixed-width
integer fields are eligible. Generated C++ verifies the target size and copies the original bytes.
The compiler host never reinterprets the bytes as a native structure.

The fixture uses a user-defined eight-byte payload twice, mutates one copy independently, and
checks that a failing slice in a second field triggers a runtime initialization exception.
CoreCLR, SDK NativeAOT, WindAOT x64 on and off and x86 on returned 100, with both WindAOT CPU
modes agreeing. Both x64 upstream runs validated the two GUIDs and stopped at
`TestStaticInterfaceMethod.SimpleStaticInterfaceMethodCall` line 1356 (0xC0000409).

## Constrained static interface calls

[TypePreinit](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs#L486)
requires a direct resolution with no runtime lookup. The evaluator checks a local helper's
single concrete value-type argument and its generic constraints, then asks WindAOT's interface
resolver for the exact implementation. It checks both parameter and result types. A default
static method or the value type's own implementation can pass. Ambiguous dispatch and
unverified type initialization keep the runtime path.

The probe checks a default method, an explicitly implemented overload, an abstract static slot
and a runtime-only implementation that increments an external counter. CoreCLR, SDK NativeAOT,
WindAOT x64 on and off and x86 on returned 100. Both WindAOT CPU modes agreed. Upstream x64
passed the static interface calls and stopped at `TestConstrainedCall.ConstrainedCall` line 1397
(0xC0000409) in both CPU modes.

## Unboxed constrained instance calls

A constrained generic helper can borrow a caller's local structure for a direct instance call.
The resolved method must belong to the exact value type. An interface default that could
require boxing is ineligible. Borrowed addresses may not escape via a helper result.

The probe mutates one local twice, retains snapshots with different values and checks that a
method with an observable side effect runs once at first access. CoreCLR, SDK NativeAOT,
WindAOT x64 with the option on and off and x86 with it enabled returned 100. CPU masking
preserved the results. Upstream passed the constrained mutation and stopped at
`TestTypeHandles.Foo<char>` line 1423 (0xC0000409) in both x64 runs.

## Type handles

As in `TypePreinit.cs` for `Type.GetTypeFromHandle`, `Type.op_Equality` and
`Type.get_IsValueType`, exact type tokens can supply interned type values and predicates.
Primitive arguments on proven static call paths participate in the existing generic policy.
Primitive and local open generic definition fields use the runtime's usual type object
lookup, including its scoped definition identity. A pointer to a primitive can participate
in predicates. Pointer type objects, unknown arguments and mutable dependencies stay lazy.

The fixture checks two closed generic types, a readonly dependency, object identity,
an open definition used only through the stored type, value/reference/pointer predicates
and a mutable dependency whose value changes before first access. CoreCLR, SDK NativeAOT,
WindAOT x64 with the option on and off and x86 with it enabled returned 100. The CPU mask
preserved the results. Both upstream x64 runs passed the type tests, then stopped at
`TestIndirectLoads.LdindTester` line 1488 (0xC0000409).

## Integer loads through local and parameter addresses

The evaluator keeps the slot index and storage for `ldloca` and `ldarga` of fixed-width
integers. An address can be converted to a native pointer and read by a same-width
integer `ldind`. Like the load in `TypePreinit.cs`, the opcode controls extension to stack
width. Cross-width loads and addresses escaping the frame are unsupported.

An initial negative probe queried only the constructor of an otherwise unused type.
SDK NativeAOT omitted the row, so it could not establish whether the evaluator had
accepted the body. The negative probe now reads a field and checks that a method with an
observable side effect still runs once at first access. The positive probe checks both
directions of extension and four integer widths. CoreCLR, SDK NativeAOT, WindAOT x64
on and off and x86 on returned 100. Upstream x64 passed these indirect loads and stopped
at `TestInitBlock.Simple` line 1523 (0xC0000409). CPU masking preserved the results.

## Bounded static byte fills

`initblk` and the CoreLib `Unsafe.InitBlock` and `InitBlockUnaligned` managed-byte overloads
accept a zero- or one-byte fill of an ordinary byte static on the owner. As in Microsoft's
`TypePreinit.cs`, the size check is against the addressed field. A larger write discards
the speculative plan. The original overrun test then observes the native runtime layout,
which happened to place its two bytes together in both x64 runs. The evaluator makes no
assumption about adjacency.

The fixture checks zero and one byte plus a length supplied by a mutable dependency.
CoreCLR, SDK NativeAOT, WindAOT x64 on and off and x86 on returned 100. The original
passed both block tests and `TestDataflow`, then stopped at `TestConversions.IntConversions`
line 1708 (0xC0000409) in both x64 CPU modes.

## Unchecked conversions

Following `TypePreinit.cs`, signed integer to floating-point conversions round at
the requested precision. Finite floating-point to integer conversions saturate at
the destination width, including byte and short. Native integers are modeled with
their wide bits and the narrow truncation. If these produce different fixed-width
results or cannot represent both native results, evaluation falls back to runtime IL.
This also preserves the exception path for checked overflow.

The fixture exercises saturation, truncation, rounding, a pointer-width-dependent
round trip through `nint` and a checked overflow. SDK NativeAOT, CoreCLR, WindAOT x64 on
and off and x86 on returned 100. CPU masking preserved the results. Upstream x64 passed
all five conversion groups and stopped at `TestVTables.IUnknownImpl` line 1872
(0xC0000409) in both CPU modes.

## Managed function pointer tables

The first subset of `TypePreinit.VTableLikeStructValue` handles default-packed sequential
structures with only managed function pointers. An exact static method can be stored
in a signature-compatible slot or the slot cleared with `initobj`. The final value
retains the callable body and uses its real address. Integer addresses remain lazy.

The fixture checks overload identity, calls a private target reachable only through
the pointer, verifies its side effect at call time and clears one slot while keeping
another. A numeric address is checked without calling it. CoreCLR, SDK NativeAOT,
WindAOT x64 on and off and x86 on returned 100. Both CPU modes agreed. The upstream
executable still stops at `TestVTables.IUnknownImpl` line 1872 (0xC0000409). Emitted C++
contains the method addresses for the subsequent simple and cleared tables. Those
upstream assertions have yet to execute.

## Readonly static addresses and table copies

An initialized readonly field with a known value can supply an address to
`Unsafe.AsRef` and `Unsafe.AsPointer`. As in Microsoft's `ByRefValue`, equality at
offset zero compares storage identity. Foreign addresses never allow writes.
For `ldobj` and `stobj` a function table prefix must fit and match each slot's
signature. Copying preserves the other slots and does not share a mutable table.
An address helper with a required initializer first evaluates that dependency in
the same tentative plan. A side effect or cycle prevents the commit.

The fixture checks a prefix overwrite, an independent copy followed by a clear,
pointer identity for two distinct fields holding equal values, and an address
helper whose constructor must run once at first use. CoreCLR, SDK NativeAOT,
WindAOT x64 on and off and x86 on returned 100. CPU masking preserved the results.
The emitted upstream copies retain all expected method symbols, but both x64
runs still stop before these assertions at line 1872 (0xC0000409).

## Unmanaged function pointer conventions

The CLR identity model normalizes unmanaged conventions. The evaluator separately
checks the field's raw calling convention and the target's CoreLib
`UnmanagedCallersOnlyAttribute`, following the interop facade to its definition.
Only matching platform, member function, Cdecl or Stdcall signatures are accepted.
The emitter still uses WindAOT's normal callable entry points and native prologues.

An initial direct-assembly check rejected the facade and the fixture returned 81.
After resolving the forwarded attribute, the fixture compares all four addresses and
calls each 2,048 times, including pointer arguments. An intentionally mismatched cast
only compares the address and retained its runtime initializer in generated C++.
CoreCLR, SDK NativeAOT, WindAOT x64 on and off and x86 on returned 100. The CPU mask
preserved results. Both upstream x64 runs still stop at line 1872 (0xC0000409).

## Publishing CCW callbacks

In Microsoft's `nativeaot/System.Private.CoreLib/src/System/Runtime/InteropServices/ComWrappers.NativeAot.cs`,
`GetIUnknownImpl` writes three function addresses. The locked CoreCLR library forwards
to a runtime call. WindAOT uses the same three CCW implementations for a runtime call
and a statically initialized table. The shared address helper does no registration.
Dynamic calls still enable callback registration before publishing the addresses.
For preinitialized tables on nongeneric classes with precise initialization, the
original first-use sites enable the same registration, including readonly consumers.
Running the global registration action at startup could affect unrelated host threads.

`evaluation/StaticCallbackPublication` exercises publication separately. From an MSVC
x64 shell, build its Release project. Compile `Host.cpp` with `cl /EHsc /O2 /MT /c`
and put the resulting object into a static library with `lib /OUT:Host.lib Host.obj`.
Export the managed DLL with the fixture options above and `--custom-native-main executable`.
Pass the absolute library path as `-DWINDAOT_NATIVE_MAIN_LIBRARY:FILEPATH=...` to
the generated CMake project. Use the default threaded GC. Run the executable once
per argument in a fresh process with `field`, `copy`, `method`, `reflection`, `direct`
or `handle`. The last two exercise both forms of `RunClassConstructor`.

With and without preinitialization, incremental GC 0 and 1, and default and masked
CPU features, all 48 x64 processes returned 100. On fresh native threads, the callback
prologue left an unregistered thread unregistered before first use and registered it
afterward. The host explicitly disabled its own opt-in before each probe.

The cumulative fixture compared all three addresses to an ordinary runtime call.
CoreCLR, SDK NativeAOT, WindAOT x64 on and off and x86 on returned 100. Both CPU modes
agreed. Upstream x64 now passed the three vtables, copies, negative scenarios and
address equality. It stopped at `TestComInterfaceEntry.VtableEntries` line 2168
(0xC0000409) in both runs.

## COM interface entries

Following `TypePreinit.ComInterfaceEntryArrayValue`, a sequential, default-packed
structure of CoreLib `ComWrappers.ComInterfaceEntry` fields can hold interface IDs
and addresses of readonly static function tables. The evaluator interprets the
actual CoreLib eleven-argument Guid constructor IL and emits the nested fields.
Both signed and unsigned overloads are covered. An initial overly broad constructor
lookup attempted to resolve unrelated types. The lookup now first verifies a
runtime Guid token, and the temporary receiver is borrowed only for the constructor.

The probe compares both IDs, compares both addresses, calls through an entry and
checks a numeric pointer stays lazy. CoreCLR, SDK NativeAOT, WindAOT x64 with the
option on and off and x86 with it enabled returned 100. Both CPU settings agreed.

Upstream x64 passed the COM entry checks, then failed in `Assert.IsPreinitialized`
with a null reference (0xC0000409) in both runs. The next call, at line 2182,
passes the nullable result of `Type.GetType` for the private nested type
`System.Runtime.InteropServices.ComWrappers+VtableImplementations`. This type is
defined in Microsoft's `ComWrappers.NativeAot.cs` and present in the SDK NativeAOT
11.0.1 framework assembly. The locked CoreCLR 11.0.1 assembly omits it. Comparing
the type definitions with `ilspycmd --disable-updatecheck -l c` gave these inputs.

| win-x64 System.Private.CoreLib.dll | SHA-256 |
| --- | --- |
| SDK NativeAOT framework | `8A14A3BE3F10929901F54172683D4EA4FC13163B31FF5EAFED818B316BA14671` |
| Locked WindAOT CoreCLR target | `A2C49B54B6F3D0E2FA924A45FB0541630F7C0320074D928D324A2B319EA4C03B` |

The full WindAOT executable still fails here. No substitute type was introduced.

## Separate calls into the unchanged assembly

The [supplemental driver](preinit-tail/Program.cs) invokes one public static
`Run` per process on the internal test classes. It leaves exceptions unhandled.
These calls have different reflection roots and no preceding tests, so they cannot
substitute for the full program's exit 100. A driver exit 0 means the selected
void method returned normally. The driver referenced the same
`Preinitialization.dll` as the full program. Its copied dependency also had
SHA-256 `6460d99470fa8d171016625dd1a99f460254d8b21c4a9ea8f857dfa23f698c3b`.

From the repository root, set `$original` to the absolute path of that managed
DLL, `$pack` to the locked runtime pack and `$out` to a fresh output directory.
Use the same SDK package source as the [Windows runner](README.md#reproduce).

```powershell
$p = 'evaluation/NativeAotSmokeTests/windows/preinit-tail/PreinitTail.csproj'
dotnet build $p -c Release -p:OriginalAssembly=$original -o "$out/managed"
Get-FileHash $original, "$out/managed/Preinitialization.dll"
dotnet publish $p -c Release -p:OriginalAssembly=$original -p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64 -o "$out/sdk"
windaot "$out/managed/PreinitTail.dll" -r "$out/managed/Preinitialization.dll" --platform windows --target x64 --runtime-pack $pack --jobs 1 --reflection-discovery retained --reflection-members usage --preinitstatics -o "$out/tailx64"
```

Build the exported project as in the runner. Run each executable with one of
`bcl`, `bounds`, `nan` and `division` in separate invocations.

Before this change, the x64 WindAOT driver returned normally for array bounds
and division overflow. The NaN test failed at line 2240 because the initializer
was still lazy. [Microsoft's TypePreinit](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/TypePreinit.cs#L1373-L1419)
uses floating equality and negates the opposite ordered comparison for `.un`.
WindAOT now carries non-finite literals through locals and calls for these
comparisons. It still declines non-finite field stores and integer conversions.
The probe tests NaN on either side, signed zero, infinity, comparison branches
and an unordered path that must delay an external write until first access.

| Original method | CoreCLR x64 | SDK NativeAOT 11.0.1 x64 | WindAOT x64 | WindAOT x86 |
| --- | --- | --- | --- | --- |
| `TestPreinitializedBclTypes.Run` | Null reference at 2182 | 0 | Null reference | Null reference |
| `TestArrayLoadBounds.Run` | 0 | 0 | 0 | 0 |
| `TestFloatNaNComparison.Run` | Lazy at 2240 | 0 | 0 | 0 |
| `TestDivisionOverflow.Run` | 0 | 0 | 0 | 0 |

The failing reflected calls raised `TargetInvocationException` with the listed
inner exceptions. The process codes were 0xE0434352 on CoreCLR and 0xC0000409
on WindAOT. The independent `StaticInitializers` probe returned 100 on CoreCLR,
SDK NativeAOT, WindAOT x64 with the option enabled and disabled, and WindAOT x86
with it enabled. The full unchanged x64 WindAOT program still exited 0xC0000409
in `Assert.IsPreinitialized` with a null reference. WindAOT results agreed with
the default CPU feature set and `DN2CPP_CPU_FEATURES=none`.
