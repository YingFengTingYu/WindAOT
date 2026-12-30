# Windows x64 repair log

Use the pinned runtime archive and Windows harness in [README.md](README.md). These are intermediate results after the frozen first run. Focused programs are independent compiler regressions. The last column describes the **original** SmokeTests project and the furthest stage actually reached at that point.

| Change | Focused native checks | Original project result |
| --- | --- | --- |
| 41b87415 | CurrentMethod 14, MethodHandleIdentity. Default and untrimmed exports, ordinary and incremental GC | AttributeTrimming executed past the caller name check, then failed its attribute policy assertion. Reflection and Reflection_FromUsage next stopped on Assembly.EntryPoint during export. |
| 9bcbcda2 | InterfaceMap 23 and GvmCalls. Default and untrimmed interface maps, both GC modes | FrameworkStrings/Baseline linked and returned 100 in two runs. |
| 320c9c4f | ByRefChar 15 including explicit widths, return references and a native DLL, both GC modes | PInvoke reached the by-value HandleRef case during export. |
| e6f9d3ea | DependentReachability 16 including self-retention, chained dependencies and concurrent mutations. Unity and upstream collectors in both modes. HandleSlots passed. Java bridge probes passed on Windows only. | Preinitialization linked and ran. The first failing assertion required preinitialization of TestHardwareIntrinsics.Simple1. Later GC checks were not reached. |
| Recursive generic imports | RecursiveGenericCalls 20, RecursiveGenericFields 13, GvmCalls. Both GC modes. Both new programs also ran with ILDiet off and reflection trim level none. | UnitTests passed the former instantiation and layout failures during export. Conversion then stopped at TestStaticInterfaceMethods.TestVariantInterface on IVariant<Mid>.WhichMethod. No UnitTests native result yet. |
| Variant static interface calls | VariantStaticCalls 13 including actual default owner, direct and delegate calls, generic and explicit implementations, hiding and base ordering. CoreCLR and SDK NativeAOT agreed. Both WindAOT GC modes passed, as did InterfaceMap. | UnitTests exported, linked and ran. Delegates passed. BasicThreading failed a thread-state check, Generics lacked a closed type from a static field, and Interfaces failed the default variant ordering case before the static interface tests. The process terminated at a worker starvation assertion with 0xC0000409. |
| Closed methods from static type producers | ReflectedGenericCalls 8 under CoreCLR and both WindAOT GC modes, default and untrimmed, including an external generic owner. The SDK NativeAOT control passed the first seven and threw InvalidOperationException for the extra MetadataToken assertion. | StackTraceMetadata linked and ran past the reflected static interface test. Both lost-type diagnostics disappeared. The next failure was CreateDelegate on an open struct receiver. |
| Open struct delegates | OpenStructDelegates 12 using SDK NativeAOT as control, default and untrimmed WindAOT, both GC modes. Includes aliasing, writes before a throw, identity, invalid bindings and a boxed control. CoreCLR itself threw ArgumentException reading Delegate.Method for an open generic struct receiver. | StackTraceMetadata completed BodyFoldingTest and failed to obtain DiagnosticMethodInfo from a new StackFrame. |
| StackTraceSupport=false | StackTracePolicy 8 matched SDK NativeAOT with both GC modes. A conflicting feature substitution failed before export. CoreCLR retained current trace names with this switch. | StackTraceMetadata_Stripped linked and returned 100 with the original STRIPPED define and runtime switch. WindAOT reports an unavailable stack in this mode. SDK NativeAOT prints image offsets. Neither emitted managed frame names in this run. |
| DiagnosticMethodInfo | Extended StackTracePolicy matched SDK NativeAOT for 19 checks enabled and 16 disabled in both GC modes. The enabled checks also passed with trimming off. Covers virtual dispatch, a boxed generic multicast tail, reflection-bound delegates, skipped frames and the exception throw site. | StackTraceMetadata_Stripped still linked and returned 100. StackTraceMetadata passed the five nested frame checks and stopped at a strict reflection metadata diagnostic on GetMethodSecretly. Frame diagnostics grant no access to a MethodBase or to source file and line information. |

## Recursive imports and layouts

The tests use the locked win-x64 CoreLib and Release C++11 output. Set `DN2CPP_GC_INCREMENTAL` to 0 and 1 in separate processes. The two new programs use exit 100. Pass a nonempty argument to RecursiveGenericCalls to print the first rejected depth. In normal mode a shallow call must complete. The AOT branch checks the first failing depth, the caller-visible side effects for values and classes, and catchability at depth 100. The JIT branch exercises the boundary without expecting AOT import failures.

| Closed call | SDK NativeAOT 11.0.1 | WindAOT |
| --- | ---: | ---: |
| Value, owner, constructor, explicit interface | 4 | 4 |
| Reference, array, virtual helper, inherited factory | 5 | 5 |
| Mutual recursion | 8 | 8 |

The compiler follows open parameter substitutions over live calls and dispatch. A proper substitution must flow back into its originating formal parameter. Permutations, constant substitutions, non-recurring growth and already-deep stable arguments are tested separately. The existing absolute instantiation limits remain independent. Reference field recursion can terminate at type identity. Explicit deep field access still requires real layout and metadata.

Both new programs matched their CoreCLR control output. SDK NativeAOT also returned 100 for RecursiveGenericCalls and the initial 11 field checks. After adding the two array-of-recursive-reference checks, the separate SDK 11.0.1 compiler was stopped after 150 seconds without completing code generation. The extended field program has no SDK NativeAOT result. It did run under CoreCLR and WindAOT.
