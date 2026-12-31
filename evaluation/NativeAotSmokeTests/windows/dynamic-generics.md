# DynamicGenerics on Windows x64

The [Windows harness](README.md#reproduce) builds the original
[dotnet/runtime project](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/DynamicGenerics).
The 11.0.1 win-x64 source pack, original project, entry point and rd.xml
are unchanged. Discovery uses retained members with the roots profile.
Only exit 100 counts as a full pass.

* The fresh SDK NativeAOT 11.0.1 control returned 100 with 77/77.
  Its image SHA-256 is `c6a0acf89b3fe2dd59c6fdb6453e6c1ba1af6c8609cec6bc076ae3db01dc9e71`.
* The ordinary Release DLL SHA-256 is `dd5662b41fff5ab35b109a342e4ddfd9d410e68b98329d16f0ddcb9b24354731`.
  Each focused rebuild below uses this same DLL and the original runner options.
  The directive SHA-256 is `c82d8128a6d3045260f99d0c8dce5eb7ff731ebea13121d048371fbb734bd402`.
* The initial developer shell had an oversized PATH. After correcting the shell,
  CMake and Ninja built the unchanged export in a fresh Release directory.
  WindAOT `4a4e63f4` reproduced 60/77, exit 17. Later runs reused the native
  runtime only after comparing the exported native source trees.

## Array constructors

[RuntimeArrayTypeInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeArrayTypeInfo.cs)
exposes a constructor for each prefix of consecutive single-dimensional,
zero-based array levels. The new rows share the existing reflection binder
and use the array allocator for each child. Rectangular arrays retain their
separate length and lower-bound signatures.

[ArrayConstructors](../../ArrayConstructors/Program.cs) returned 100 for 18
checks on CoreCLR, SDK NativeAOT and WindAOT in both GC modes. The SDK
warned about the dynamic array type and its constructor annotations.
The original DynamicGenerics image
`ac552557e3f7c1a593f585c8b91ec9b19239d3ca359d652c4698e49404dbd66c`
reached 61/77, exit 16. Only `ArrayTests.ArrayTests.TestArrays` changed.
The same named result repeated with incremental GC disabled and enabled.

## Generic construction through local helpers

[NativeAOT's HandleCallAction](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/Compiler/Dataflow/HandleCallAction.cs#L62-L190)
checks the supplied instantiation and its constraints, and records dependencies
whose exact types still depend on the calling context. WindAOT's existing
closure and member selection now also see the Type inputs of a direct call.
Each call supplies a separate tuple. A known positive alternative in a mutable
dictionary does not erase the diagnostic for other possible values.

[GenericReflectionCalls](../../GenericReflectionCalls/Program.cs) covers two
different closed owners and methods, a rejected constraint and both public
and nonpublic lookups returned by local helpers. Its SDK directive names the
reference-sharing shape over Object. The SDK reported trim and dynamic-code
warnings. CoreCLR, SDK NativeAOT and WindAOT returned 100 on all seven checks.
Before replaying the original arguments during late member selection, the
WindAOT run stopped at the second closed owner's constructor.

The original project progressed from 61 to 66 with direct calls and to 67 with
the returned lookup. Reapplying selections in the same calling context reached
73/77, exit 4, on the integrated `ebc003ba` base. The last image SHA-256 was
`650dd43ce0bdfa1d37b88014d0d17d443f7d47ec16b4dd5a16148a45bd380813`.
Default and both explicit GC modes returned the same named results at each
stage, with no previous pass lost. The remaining failures were
`TemplateDependencyFromGenArgsTest`, `TestInstanceFieldsOnDerivedType`,
`TestInstanceFields` and `ThreadLocalStatics_Test`.

## Enclosing TypeDefs and forwarded TypeInfo values

[RuntimeConstructedGenericTypeInfo](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Reflection/Runtime/TypeInfos/RuntimeConstructedGenericTypeInfo.cs#L197-L203)
uses the definition's declaring type. In WindAOT an enclosing generic definition
can lack any closed instance. Its identity, ancestry and formal parameter records
are now emitted even in that case. An enclosing identity alone does not select
any method bodies. [RuntimeType.NativeAot](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/RuntimeType.NativeAot.cs#L434-L466)
distinguishes the actual arguments of a constructed type from the formal
parameters returned by GetGenericArguments on a definition.

[NestedTypeOwners](../../NestedTypeOwners/Program.cs) returned 100 with 17
checks on CoreCLR, SDK NativeAOT and WindAOT in both GC modes. All reported
two formal parameters and zero actual arguments on the open enclosing type.

The original project gained `TemplateDependencyFromGenArgsTest` at 74/77.
Both instance-field tests passed after following the constructed TypeInfo to
the next direct helper. The replay follows the inputs actually present in the
live reflection expressions, stops on recursive call chains and retains the
unknown alternatives. The integrated image after the argument distinction
had SHA-256 `9ff2da0a2fc9297d6331983676f71878bd8152013d25eadac3abf5a1b34b4969`.
It reached 76/77 in the default and both explicit GC modes, with the sole
failure in `ThreadLocalStatics_Test` at an invocation through a MethodInfo array.

## Member arrays

[MemberArrayCalls](../../MemberArrayCalls/Program.cs) passes MethodBase and
MethodInfo vectors to helper methods. It covers loop reads, a constant index
and two distinct generic static field owners. Before the change the original
lookup succeeded, then invoking the first setter failed. CoreCLR and SDK
NativeAOT returned 100. WindAOT now also returned 100 by default and in both
GC modes. The new closed mappings on each supplied type were Set, Add and
Show. The constant-index read did not select the unrelated Unused method.

The compiler records the stores preceding a single transfer of a local member
array and keeps the escape diagnostic. Aliased or repeated allocations are
excluded from this transfer. The original project then completed the
single-threaded part of `ThreadLocalStatics_Test`, with the remaining failure
in a task reading captured Type arguments. This stage still returned 1.

## Captured arguments

[CapturedTypeArguments](../../CapturedTypeArguments/Program.cs) passes two
different pairs of Type values to a task and reverses a third pair inside
a returned delegate. The compiler records the enclosing MethodDef and
parameter position when a non-generic method stores a Type in a compiler
generated instance field. A lambda's own arguments have separate identities.
The analysis does not assume that the field is immutable.

CoreCLR, SDK NativeAOT and WindAOT each returned 100. The WindAOT export
contained closed Read forwarders for First/Second, Second/Third and
Third/First, without a cross product of unrelated inputs. The original
[thread statics test](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/DynamicGenerics/threadstatics.cs)
then completed its parallel section. All 77 original tests passed, exit
100, on the default run and with incremental GC disabled and enabled.
The only change in the list of passing names from the previous run was
`ThreadLocalStatics.TLSTesting.ThreadLocalStatics_Test`. This image built
on `26d2bf9a` with the capture change had SHA-256
`c021ce78b1fa67747c765fddc385d91b6d72fb3bb21caa46c6f9c57200e6a1a1`.
Discovery still reports alternatives it cannot statically resolve.
