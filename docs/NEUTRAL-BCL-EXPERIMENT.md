# Neutral BCL research (experimental)

This is an independent source experiment, not a replacement for the runtime packs or a production CoreLib. The branch starts at main 7569571 and must not be merged into ongoing main development just because the small probe passes.

## Why the same existing CoreLib IL is not necessarily portable

Use the actual Microsoft .NET 11.0.1 tag, not reference assemblies:

* [IntPtr.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/IntPtr.cs) selects the concrete Int32/Int64 implementation alias at preprocessing time. Its Size, MinValue/MaxValue, conversion checks, hash and native-integer multiplication therefore have target-dependent implementation IL. Rewriting only the Size getter cannot restore omitted overflow checks or algorithms.
* [BitConverter.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/BitConverter.cs) initializes its readonly endian flag at build time from BIGENDIAN. Any downstream source branch removed by preprocessing cannot be restored by changing the field.
* [OperatingSystem.cs](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System/OperatingSystem.cs) compiles OS predicates to target-specific constant results. Exporting the Windows implementation assembly on Linux is therefore not equivalent to exporting an OS-neutral assembly.
* [System.Private.CoreLib.Shared.projitems](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/System.Private.CoreLib.Shared.projitems) also selects different whole source files, e.g. RandomAccess and FileStreamHelpers Windows versus Unix, and conditions based on architecture and the Mono/CoreCLR/NativeAOT runtime flavor.

WindAOT already employs tightly scoped target corrections (see MethodCompiler.ProcessArchitecture.cs and BitConverter initializer handling in MethodCompiler.cs). Those are useful bridges, not a general algorithm for reconstructing branches already lost in IL. Reference assemblies are contracts, not implementations.

## Proposed separation

1. **Shared managed implementation IL:** use CLI native integer operations, sizeof on native types, portable managed algorithms and runtime-independent data formats. Expose target-dependent values as calls/fields whose meaning is defined by the target, not constants fixed by the host compiler. Keep Microsoft's implementation and tests where possible.
2. **Target facts:** pointer width, byte order, OS family and target architecture are resolved through the compiler's target profile. Distinguish OS architecture from process architecture; include actual calling convention, ABI variant (e.g. PPC64 ELFv1/ELFv2 and MIPS o32/n32/n64), alignment requirements, available instruction sets and native API level. A runtime's target architecture and OS cannot be inferred from the converter host.
3. **PAL adapters:** a single managed contract for allocation, thread/GC cooperation, files, time, sockets, dynamic libraries and process operations; platform-specific managed IL/internal calls and C++ implementations may differ. Preserve platform-specific capabilities and errors rather than emulating a POSIX file descriptor with an incompatible Windows HANDLE.
4. **Runtime flavor:** choose a defined CoreLib contract (CoreCLR-like or Mono-like, with an explicit WindAOT runtime boundary). Internal calls, QCalls, GC/object layout, reflection and generic runtime metadata are not ordinary portable C# APIs. Do not combine CoreLib fragments from incompatible flavors or versions blindly.
5. **Target-aware trimming:** the linker can remove unreachable target branches *after* target facts are known, and keep reflection dependencies. Native interop signatures and layouts must still be checked against the selected C ABI/compiler. Separate per-target compilation is allowed; the shared managed IL should remain identical wherever the semantics permit it.

Migration should be source-level rather than a global binary pattern replacement: inventory upstream preprocessor/source-file conditions, refactor one subsystem at a time into neutral implementation plus explicit platform contracts, preserve version-matched compatibility tests, and compare against official CoreCLR/NativeAOT on targets they support. Track each local patch against the upstream version, avoid broad hand-written replacements of pure managed BCL algorithms, and do not require all architecture-specific code to be shared.

## Minimal prototype

The two projects in [evaluation/NeutralBclPrototype](../evaluation/NeutralBclPrototype) split target-neutral managed logic from a Linux-native process-id adapter. They are **not** an actual fork/rebuild of System.Private.CoreLib. The probe exercises target pointer size, sizeof, byte order, OS selection, native-width struct layout, checked native-int conversion and invocation of a native API through a managed callback.

Build the DLLs once and keep their checksums unchanged. Export the input from this experiment with a known working WindAOT tool (the Linux reference branch can exercise extra architectures), then compile/run for x64, x86 and a 64-bit big-endian target. Record whether one C++ source export works for all three without editing generated code. A failing case is a useful constraint; do not silently substitute another target-specific BCL or disable GC to obtain a pass.

The current prototype deliberately does **not** establish Windows/Unix sharing of the entire official BCL, target-neutral bootstrapping of CoreLib itself, or correctness of all target-specific methods and native ABI calls.

### Initial source inventory

A static count on the pinned tag found 7 target-width preprocessor condition lines in IntPtr.cs, 8 in UIntPtr.cs, one endian condition in BitConverter.cs and 31 OS/target condition lines in OperatingSystem.cs. The shared project-items XML has 2,137 Compile Include entries; 515 have an entry or enclosing group condition mentioning one of the scanned OS/platform/architecture/runtime-flavor properties, of which 38 explicitly mention the Mono/CoreCLR/NativeAOT feature flags. These are source-selection hints (not counts of distinct APIs, files requiring modification, or actual target differences). They justify beginning with a mechanical inventory and a narrow intrinsic/PAL boundary instead of editing every API by hand.

## Verified Linux matrix (2026-12-30)

The cloud experiment was repeated from the pinned branch commits using .NET SDK 11.0.101/runtime 11.0.1 and WindAOT [f802ecf](https://github.com/YingFengTingYu/WindAOT/tree/f802ecf0bcb36d9cf5b4e596446a3e685e7e3e3c). The same two managed DLLs were exported **once** with `--target auto --invariant-globalization true --portable-http`; the single C++ source tree was built with GC enabled for three actual glibc ELF targets. Optional curl/compression libraries were off; ILDiet was enabled, but removed zero types and methods for this tiny fixture. This was not a test of opposite-OS import pruning.

| Observed result | x86 | x64 | s390x |
|---|---:|---:|---:|
| ELF | 32-bit LSB i386 | 64-bit LSB x86-64 | 64-bit MSB S/390 |
| Pointer and native-word storage width | 4 | 8 | 8 |
| Little endian | true | true | false |
| OS | Linux | Linux | Linux |
| Sequential record size | 12 | 24 | 24 |
| Native-word field offset | 4 | 8 | 8 |
| Checked conversion of Int64.MaxValue to nint overflows | true | false | false |
| Native process ID positive | true | true | true |
| Exit | 0 | 0 | 0 |

Native x64 used GCC 14.2/glibc 2.41; x86 and s390x used matching Bootlin GCC 13.3/glibc 2.39 cross toolchains and QEMU 10.0.13. All eight x64 lines also matched the CoreCLR run.

Both input DLL SHA-256 hashes and all 1,384 files in the exported source/runtime tree were unchanged after every target compilation. The three executables had different image hashes and the expected actual ELF class and byte order. Exact hashes, output and toolchain details are recorded in [verified-linux-matrix.json](../evaluation/NeutralBclPrototype/verified-linux-matrix.json).

**Conclusion:** Native-width CLI operations, target-selected byte order, checked arithmetic, sequential record layout and an injected native-call adapter can behave correctly on 32-bit, 64-bit and big-endian targets from byte-identical managed inputs and a single C++ source export. This is a real but narrow proof of the feasibility of shared implementation IL. It used WindAOT's existing x64 CoreLib corrections; it does not show that the entire original x64 CoreLib is neutral, that every BCL method is correct, or that Windows/Unix differences have been solved.

## Next discriminator and staging recommendation

Microsoft's [shared CoreLib design notes](https://github.com/dotnet/runtime/blob/v11.0.1/src/libraries/System.Private.CoreLib/src/README.md) describe sharing much of the source across CoreCLR, Mono and NativeAOT while supplying runtime-specific whole-file and partial-class implementations. This is a practical upstream precedent for keeping one source baseline and narrow adapters instead of demanding a universal precompiled DLL. For WindAOT, the next staged experiment should:

1. Keep the shared prototype Core DLL byte-identical. Supply separate thin Linux `getpid` and Windows `GetCurrentProcessId` adapters, with matching native signatures and normalized results.
2. Build using the correct target framework/runtime implementation on each OS first. Test trimmed and untrimmed paths, inspect the generated/native import sets, and check that the opposite OS import is absent or deliberately isolated in an unselected adapter. A deliberately unavailable **inactive** import in the tiny test fixture can reveal if target facts are evaluated before reachability; it must never be invoked.
3. Refactor a small upstream source slice (native integer conversion/range checking, then file read/seek) against the explicit target/PAL contract, comparing tests on each target. Do not replace the entire BCL with hand-written implementations, conflate architecture with OS, or turn runtime API availability into a compile-time assumption solely because of the minimum OS version.

No Windows execution, OS-crossing BCL comparison, or broad upstream source port is claimed in this branch yet.
