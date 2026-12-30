# Official NativeAOT smoke baseline: Linux x64

Pinned upstream runtime ee358105ac01d75539f3b08a5afd8230664af4ff (MIT),
VMR d203efbcc95e6e682202de9bfe890a1bfd20a3f9, .NET 11.0.1; WindAOT
b9fe2c8c036dd42a138fdc2c44019faf5d01791e with the separate Linux producer-only
task-host fix b3401154911ba5378eaff1512a25977773c59836, source CoreCLR 11.0.1
linux-x64 pack, CoreLib SHA-256 2e5433bfa80a3db4491a85c4dc41b2c65339ec67e7eb6975c7b8c080683e5764.
SDK 11.0.101. All application/test sources remained unmodified.
This is a frozen baseline, not an assertion that a later WindAOT main has these
same gaps. A new main needs a new run and independent reports.

## Counts and scope

Source inventory: 29 original csproj files, 26 top-level smoke projects
(including SharedLibrary's special native-driver test), and 3 dependency-only
library projects. Thirteen original top-level projects have a managed build
and actual stock execution report; all 13 managed builds succeeded.
Ten have actual WindAOT exports attempted: 7 converter failures, 3 native
builds completed and independently executed. Of those three native runs:
one prerequisite exit42 (server GC), one true runtime generic-reflection failure
(signal6), one original size-policy contrast (exit1, before SIMD checks).
There are three additional known configuration/descriptor prerequisites
(no equivalent native attempt). No complete native smoke project has returned
its original expected exit100. This is not a percentage of all managed
runtime APIs or a fraction of all internal individual assertions.

The independent CoreCLR control completed the expected 100 for 2 of 13
projects. Many official NativeAOT assertions intentionally depend on NativeAOT-specific
metadata, code-ordering, compiler preinitialization, resource elimination,
or binary size and do not match untrimmed JIT behavior. The stock NativeAOT SDK
binary control did not build (two NETSDK1207 attempts), so no NativeAOT
machine-code pass count is claimed.

## Full inventory

| Original csproj path (relative to SmokeTests) | Actual stage / reason |
| --- | --- |
| AttributeTrimming/AttributeTrimming | Managed pass; exporter GetCurrentMethod missing |
| ControlFlowGuard/ControlFlowGuard | Not run; original Windows-only executable control-flow-guard test |
| Determinism/Determinism | Not run; ILC specific object pairs and single-threaded compilation harness unadapted |
| DwarfDump/DwarfDump | Not run; original ILC il.cpp DWARF/SuperFileCheck infrastructure requires separate adapter |
| DynamicGenerics/DynamicGenerics | Managed pass and stock control; original rd.xml contract unmapped |
| Exceptions/Exceptions | Native ELF exits 42 (Server GC prerequisite); later exception assertions untested |
| FrameworkStrings/Baseline | Managed pass and stock 100; exporter Type.GetInterfaceMap missing |
| FrameworkStrings/UseSystemResourceKeys | Managed pass and stock control; resource-key BCL pack unavailable |
| HardwareIntrinsics/X64Avx | Not run; ILC instruction-set option and compatible host policy unadapted |
| HardwareIntrinsics/X64Avx10v2 | Not run; original unconditional CLRTestTargetUnsupported=true |
| HardwareIntrinsics/X64Avx2 | Not run; ILC instruction-set option and compatible host policy unadapted |
| HardwareIntrinsics/X64Avx512 | Not run; ILC instruction-set option and compatible host policy unadapted |
| HardwareIntrinsics/X64Avx512_VectorT512 | Not run; ILC instruction-set/vector-width options and host policy unadapted |
| HardwareIntrinsics/X64Avx_NoAvx2 | Not run; ILC instruction-set positive/negative policy unadapted |
| HardwareIntrinsics/X64Baseline | Native ELF exit1 at original size test; SIMD assertions not reached, baseline policy differs |
| MultiModule/Library | Dependency-only native multimodule library, no independent executable test |
| MultiModule/MultiModule | Not run; original multimodule native library/object-linking pipeline unadapted |
| PInvoke/PInvoke | Managed and original companion C++ build pass; exporter Unicode Char& marshalling missing |
| Preinitialization/Preinitialization | Managed pass; exporter DependentHandle::.ctor missing |
| Reflection/Reflection | Managed pass; exporter GetCurrentMethod missing |
| Reflection/Reflection_FromUsage | Managed pass; corresponding WindAOT no-metadata-trim policy still fails on GetCurrentMethod |
| SharedLibrary/SharedLibrary | Not run; original NativeLib Shared, native driver and stripped-stacktrace contract unadapted |
| StackTraceMetadata/StackTraceMetadata | Native ELF aborts on reflection-created constrained generic method body absent |
| StackTraceMetadata/StackTraceMetadata_Stripped | Managed pass and stock control; StackTraceSupport=false contract unmapped |
| TrimmingBehaviors/Library | Dependency-only project, requires upstream test-library build infrastructure |
| TrimmingBehaviors/ShimLibrary | Dependency-only project, requires upstream test-library build infrastructure |
| TrimmingBehaviors/TrimmingBehaviors | Not run; original TestLibrary/project references, descriptors and feature-switch runner unadapted |
| UnitTests/UnitTests | Managed pass; exporter expanding recursively nested generic types reaches depth cap |
| Win32Resources/Win32Resources | Not run; original Windows-only Win32 resource test |

## General work priorities

1. `MethodBase.GetCurrentMethod()`: three projects share this earliest converter blocker.
   Preserve caller method definition, including generic declaring definitions and generic
   method definitions, normal methods and constructors; maintain correct reflection metadata
   and custom attributes under trimming. Verify ordinary and generic CoreCLR/NativeAOT
   semantics and rerun the three unchanged projects.
2. `Type.GetInterfaceMap(Type)`: general virtual/interface mapping, correct signatures and
   type/target method metadata; generic array should throw the exact version-matched resource
   exception (rather than return a bogus map). Test inherited, explicit, generic, array cases.
3. Unicode by-reference P/Invoke `char&`: correct target-specific blittability/encoding,
   in/out writeback, lifetime and native ABI (not a blanket reinterpretation of all char
   or aggregate marshaling). Rerun unchanged native companion and full PInvoke test.
4. `DependentHandle` construction and GC semantics: correct dependent reachability,
   rooting, finalizers/weak references, disposal and synchronization, not a strong
   reference substitute. Rerun Preinitialization; ILC preinitialization itself remains
   a distinct implementation/strategy choice.
5. Reflection-driven closed generic discovery and recursive generic loading: the helper
   returning static typeof must yield the actual closed method body/dispatch, including
   static virtual interface constraints. Recursive expanding generic families require
   generalized sharing and appropriate runtime bounded load behavior, not simply a larger
   static recursion cap. Rerun StackTraceMetadata, UnitTests and eventually DynamicGenerics
   with an exact rd.xml type/member/closed-instantiation contract.
6. Explicit optional capability/target-policy contracts: Server GC semantics versus
   equivalent supported collector mode, resource-key pack, stacktrace stripping, ILC-specific
   ordering, CPU/ISA selection. Document and model these separately. The observed hardware
   binary-size contrast is a size consideration, not a reason to sacrifice functionality
   or older-CPU support.

No application/test identifiers should become custom runtime behavior. Do not make a
test pass by removing assertions, altering inputs, skipping feature checks, modifying
SDK support declarations, or calling a different test.
