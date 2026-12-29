# Linux architecture experiments

This branch is an independent test/reference branch. It does not establish production support or replace the platform refactoring on `main`. Tests record target admission, IL analysis, C++ compilation, ELF identity, and actual execution separately. The architecture list refers to target CPU/ABI, not the architecture of the compiler host.

## Initial baseline (main b3bb5570)

Cloud: Debian 13 x86_64, .NET SDK 11.0.101 (runtime 11.0.1), GCC for the native build, Zig 0.15.2 (Clang 20.1.2) and QEMU user-mode 10.0.13 for cross experiments. The source test is the unmodified `evaluation/RuntimePlatform`: direct and reflective architecture/pointer-size queries, RID and Linux identification. Its managed input is built once; output and exit code are checked against the expected platform identity. The use of invariant globalization and the portable HTTP selection is explicit. A single probe does not certify all BCL, GC, interop or application behavior.

| Target | Initial explicit CLI | Execution evidence |
|---|---|---|
| x64 | Accepted, static analysis passed | glibc native ELF ran, exact CoreCLR output; exit 0 |
| x86 | Accepted | Previous repository coverage; not yet repeated on this branch |
| arm32 (ARMv7) | Accepted | Previous repository coverage; not yet repeated on this branch |
| arm64 | Accepted | Previous repository coverage; not yet repeated on this branch |
| ppc64 / ppc64le | Accepted | Previous repository coverage; not yet repeated on this branch |
| armv5 / armv6 / armv7 | Rejected as distinct target names | Not yet verified |
| riscv32 / riscv64 | Rejected | glibc cross experiment pending |
| loongarch32 / loongarch64 | Rejected | Not yet verified |
| mips32 / mips32le / mips64 / mips64le | Rejected | Not yet verified |
| s390x, ppc32, sparc64, sh4 | Rejected | Not yet verified |

The explicit CLI acceptance matrix can be repeated using `evaluation/check_linux_target_admission.py`. For unsupported names the tool emits a diagnostic and returns 2. This is distinct from actual code-generation failure. In the initial source, `auto` allows the C++ compiler to choose the architecture; this is an experimental path only and can accidentally use a host-specific CoreLib. Do not consider an `auto` executable a verified target-specific BCL.

## libc findings (secondary priority)

* x64 musl: the generated C++ runtime and dependencies largely compiled using Zig/Clang 20, but x86 AVX-512 code failed compilation because Clang requires `evex512` for some vector intrinsic ABI boundaries. This may also affect newer Clang on glibc; do not classify this solely as a musl issue.
* RISC-V64 musl: with `--target auto` and optional HTTP/compression dependencies disabled, all 65 initial C/C++ compile steps reached linking. The bundled BDWGC required `getcontext` and `__data_start`, which the static musl linking environment did not provide; no executable was produced. Do not bypass GC or fake symbols to claim a pass.
* The official `.NET 11.0.1` NuGet runtime pack for `linux-musl-x64` was available; the package requests for `linux-riscv64` and `linux-musl-riscv64` returned 404. A target-matched BCL must be obtained or built before claiming full RISC-V64 compatibility.

Prioritize glibc architecture experiments first. For targets without official runtime packs, record exactly which implementation IL was used and distinguish smoke testing from complete platform support. Track both byte orders of MIPS and PowerPC separately. New target names alone are insufficient; verify actual ELF class, machine, byte order, native pointer/struct layout, GC, virtual calls, P/Invoke and representative BCL behavior.

## RISC-V64 glibc experiment

* `--target auto`: unmodified `RuntimePlatform` produced ELF64 little-endian RISC-V (LP64D), dynamically linked against glibc 2.36. QEMU exited 0 and reported `RiscV64`, `linux-riscv64`, pointer size 8, and matching direct/reflective queries.
* The same runtime compiled repository `Portability/Program.cs` unchanged, using a .NET 11 test project. All lines exactly matched x64 CoreCLR: packed structure/union, RVA data, generic/interface call, GC with an interior reference and explicit collections, motion arithmetic, signed/unsigned `BigMul`, and 64-bit interlocked/volatile operations.
* Added the explicit experimental `riscv64` CLI/MSBuild target, exact CMake ISA and 64-bit little-endian checks, GNU cross-toolchain definition and ELF/QEMU test mapping. Generated C++ is byte-identical to the successful `auto` export for the runtime probe. An explicit export compiled and executed on QEMU with the same result; configuration with an x64 compiler was rejected.
* Both probes used Linux x64 .NET 11.0.1 implementation IL, invariant globalization, portable HTTP selection and disabled optional native HTTP/compression libraries. This establishes the tested architecture/C++ runtime behavior, not a matching RISC-V64 BCL or a complete application/HTTP/ICU support claim. The next phase should obtain/build matching implementation IL and exercise broader target-specific runtime boundaries.

## s390x glibc (big endian)

The same two probes ran under QEMU using glibc 2.36 and Zig/Clang 20. `RuntimePlatform` reported `S390x`, `linux-s390x`, width 8; `Portability` matched the expected 64-bit big-endian layout/byte readings and every architecture-independent line, including GC, generic dispatch, `BigMul`, and atomics. The explicit experimental `s390x` target was added with 64-bit big-endian and exact ISA checks, the GNU toolchain selector and ELF test mapping; emitted files matched the earlier auto export, rebuilt/ran successfully, and an x64 toolchain was rejected. This still uses exploratory x64 implementation IL; a target-matched Mono-flavor CoreLib and its runtime boundary semantics require separate work.

## ARMv5 atomic capability is not implied by pointer width

* Zig/Clang's `arm926ej_s` soft-float glibc configuration could not link even a native C compiler probe: `__sync_fetch_and_add_1`, `__sync_val_compare_and_swap_4` and related compiler-runtime helpers were missing. That is a toolchain preflight failure, not a WindAOT diagnosis.
* Bootlin `armv5-eabi--glibc--stable-2024.05-1` (GCC 13.3) successfully built a small native C++11 executable that ran with `qemu-arm -cpu arm926`. CMake found `libatomic`, but building WindAOT failed in the existing `Dn2CppTask` atomic representation/always-lock-free assertion and the finalizer ring's always-lock-free assertion. Other always-lock-free assertions cover culture root slots and POSIX signal delivery, and need separate analysis rather than blanket deletion.
* [`LinuxAtomicCapabilities/probe.cpp`](../evaluation/LinuxAtomicCapabilities/probe.cpp), built with `-std=c++11 -march=armv5te -mfloat-abi=soft -latomic` and run with `-cpu arm926`, reported pointer and atomic pointer size/alignment 4, `ATOMIC_INT_LOCK_FREE=1`, `ATOMIC_POINTER_LOCK_FREE=1`, runtime int/pointer lock-free true, and 64-bit lock-free false. The same toolchain at `-march=armv6` with `-cpu arm1176` reported both compile-time macros 2, runtime int/pointer lock-free true, and 64-bit lock-free false. The `1` value is conditional, not guaranteed; never claim all ARMv5 environments offer signal-safe atomics solely from this one run.
* Refactor reference: preserve scalar/atomic storage layout checks, separate representation from atomic capability, support non-lock-free 64-bit interlocked operations via the target toolchain, and design finalization/signal handling for targets without unconditional lock-free pointers/ints. The existing finalizer overflow path is a candidate for a wholly separate safe callback queue, but signal context must never use potentially locking atomics. Test GC stress, finalizer reentrancy, async and signal delivery independently before relaxing the assertions. No fake symbols, disabled GC or unsafe assertion suppression was used here.

## ARMv6 and ARMv7 glibc

* ARMv6 `auto`: Zig `arm-linux-gnueabi.2.36 -mcpu=arm1176jz_s`, Debian armel loader, both probes ran; the Portability output matched the expected 32-bit layout and all other values. Process identity was `Armv6`, RID `linux-armv6`; the default QEMU CPU exposed an ARMv7 OS identity, correctly distinct from the process.
* Added explicit experimental `armv6` selector, exact ARMv6 CPU check and soft-float GNU toolchain settings. The generated files matched the successful auto export. Bootlin GCC 13.3 `-march=armv6 -mfloat-abi=soft` compiled the project with `libatomic`; `readelf -A` confirmed CPU arch v6. `qemu-arm -cpu arm1176` ran it (exit 0) with both process and OS reporting `Armv6`, RID `linux-armv6`, width 4. An ARMv5 toolchain was rejected. For exact ARMv6 QEMU tests, set `--cpu arm1176`.
* ARMv7 (`arm32` in the existing CLI): Zig `arm-linux-gnueabihf.2.36 -mcpu=cortex_a9`, Debian armhf loader. Both auto probes ran and the Portability output matched expected 32-bit results, while the identity probe reported `Arm`, `linux-arm`, and width 4.
* These are exploratory host-BCL probes; neither success implies matching target BCL, old OS release, or complete app compatibility. ARMv5 remains blocked at the runtime's unconditional lock-free assumptions above.

## RISC-V32 glibc: pointer width, time64, and futex translation

* Bootlin `riscv32-ilp32d--glibc--stable-2024.05-1` GCC 13.3 and QEMU passed a native preflight: pointers 4, `time_t` 8, `off_t` 8, int and pointer atomics lock-free. The first WindAOT build was blocked by a hard-coded `dn2cpp_unix_abi.h` whitelist that assumed only ARM EABI/i386 could have 32-bit pointers.
* Generalized the Linux PAL's contract to actual type widths: Linux pointers must be 4 or 8 bytes, and ILP32 must supply 64-bit file offsets and timestamps. CMake already enables `_FILE_OFFSET_BITS=64` and `_TIME_BITS=64` for Linux ILP32. This removes the same first blocker observed on PPC32 and both MIPS32 variants, but those targets still need independent retests.
* The next RV32 compile exposed an absent `SYS_futex`; this ABI provides `SYS_futex_time64`. The two current PAL wait/wake operations pass a null timeout and may select that syscall when `SYS_futex` is absent. Native `evaluation/LinuxAtomicCapabilities/futex.cpp` reported pass on x64 (202) and RV32 (422); a future timed operation must separately map its timespec ABI.
* Added experimental explicit `riscv32` target and exact ILP32/ISA guards; because .NET 11 has no corresponding Architecture enum member, the process/OS report `-1`, with an accurate `linux-riscv32` RID. Portability and RuntimePlatform built and ran on QEMU after the two PAL fixes, including 32-bit pointer layout/GC, generic calls and wide arithmetic. The explicit runtime probe returned width 4 and both architecture values -1; no foreign enum value was invented.
* A freshly exported additional `evaluation/LinuxFileTime64` test (unmodified BCL IL with x64 implementation pack) also ran successfully on RV32: seek/write/read at offset 4 GiB + 17, verify sparse length, set/read a UTC timestamp in 2042, delete the temporary file. CoreCLR x64 passed the same probe. These are concrete ILP32/time64 tests, not complete BCL compatibility.

## Additional initial glibc runs

ARM64, x86 and PPC64LE all passed both the Portability and RuntimePlatform probes (QEMU, Debian cross glibc 2.36, Zig/Clang 20), with expected pointer widths, endianness, architecture values and RIDs. The original PPC64 big-endian case reached C++ compilation but Clang measured a 4,112-byte `dn2cpp_event_wait_multiple` frame, above the documented 4,096-byte guard; this is a per-target stack policy/implementation issue, not an endian math failure. Existing source documents the configurable ceiling; a dedicated smaller frame or a measured compatible target ceiling must be evaluated. SH4 reached C++ compile but reported native 64-bit alignment of four rather than eight for Decimal/DateTime; managed wide-value alignment must be described by target storage ABI, not an i386-only condition. The older MIPS64 Bootlin toolchain built a native executable rejected by `qemu-mips64` as invalid ELF for that emulator, so its selected N32/N64 ABI must be checked independently before testing the WindAOT runtime.

## PPC32 and MIPS32 little-endian: explicit targets

* PPC32 (big endian, Linux glibc, Zig/Clang 20, QEMU) built and ran both probes. MIPS32LE (ELF32 little endian, o32, MIPS32r2, glibc, Zig/Clang 20, QEMU) likewise built and ran both. Each Portability result matched the expected 32-bit width/layout, byte order, wide arithmetic, generic and GC results; each RuntimePlatform result reported pointer width 4, correct RID and -1 (no .NET Architecture enum member).
* Added exact CPU/width/byte-order target checks and GNU cross configuration. For Linux ILP32, managed wide storage aligns to eight bytes, independent of the native C ABI's field alignment. This is not a change to C structs used by native interop.
* Highway rejects some compiler architectures at its detection header. A configure-time compiler probe now selects the existing scalar runtime vector implementation on those targets rather than trying to build unavailable Highway headers. MIPS32LE used that fallback with GC still enabled; the native runtime export and its consumer both built successfully. This is not a performance or complete vector-intrinsic acceptance claim.

## Additional ABI and dependency findings

* PPC64 big endian: increasing the documented frame ceiling to 6144 allowed cross compilation and linking, but QEMU crashed before output. The Zig-produced file had ELFv2 flags; the selected glibc was ELFv1. Even the tiny native preflight produced ELFv2 with an explicit Zig ABI flag and crashed. A matching compiler/loader ABI is needed; neither a pointer-size nor an endianness check detects this distinction.
* LoongArch64: a verified Microsoft cross-image glibc 2.41 sysroot ran a native ELF preflight. The default Unity-fork BDWGC 7.7.0 rejects LoongArch; the existing experimental upstream BDWGC 8.2.8 supports the architecture but expects the GCC-specific `_LOONGARCH_SZPTR` macro, absent in this Clang toolchain. This is a GC/toolchain boundary, not evidence of a failed managed-code translation. Keep GC enabled for further experiments.
* The previous MIPS64 big-endian executable was ELF32 N32 with `/lib32/ld.so.1`, not ELF64 N64. Do not count that as an N64 runtime failure.

## LoongArch64 glibc: alternate collector experiment

The existing opt-in upstream BDWGC 8.2.8 collector was built using the compiler's pointer-size macro when its GCC-specific LoongArch macro was unavailable. With the collector still enabled, both Portability and RuntimePlatform ran on QEMU-LoongArch64 against the Microsoft cross-image glibc 2.41 rootfs. All Portability lines matched the x64 CoreCLR reference and RuntimePlatform reported LoongArch64, linux-loongarch64 and width 8. The new explicit `loongarch64` export produced byte-identical generated code to the successful auto run, linked and ran with the matching upstream-GC runtime, and rejected x64 as the target compiler. This target explicitly requires `-DDN2CPP_GC_BACKEND=upstream`; the Unity GC remains unchanged. The upstream collector's production-grade threading and finalization behavior still require much broader regression testing.

## SH4 and SPARC64 glibc: remaining issues

* SH4 Bootlin GCC 13.3: after the managed alignment and scalar fallback changes, Portability compiled and linked. QEMU raised SIGILL before any managed output, although the small native ABI probe ran; investigate the actual instruction/CPU and GC startup path. This is not a verified target.
* SPARC64 Bootlin GCC 13.3: native ABI probe ran correctly (64-bit big endian), and the WindAOT compilation reached the linker. The Unity-fork GC amalgamation is missing the SPARC register-window flush and stack-clear assembly (`GC_save_regs_in_stack`, `GC_clear_stack_inner`). The upstream 8.2.8 release supplies `sparc_mach_dep.S`; it should be used with the matching collector source and tested, not replaced by fake no-op routines.

## MIPS32 big-endian and PPC64 ELFv1 glibc

* MIPS32 o32 big endian, Bootlin GCC 13.3/glibc 2.39: after rebuilding with the generalized Linux ILP32/time64 header and scalar SIMD fallback, both probes compiled, linked and ran in QEMU. Portability matched all expected 32-bit big-endian results, and RuntimePlatform reported `linux-mips32`, width 4, process/OS architecture -1. Added explicit `mips32`; generated RuntimePlatform C++ exactly matches the successful auto export. The explicit target configured with a Zig MIPS big-endian o32 compiler and rejected the little-endian compiler. Actual execution was with the auto export and Bootlin runtime, not an independent explicit-target rebuild.
* PPC64 big endian, using the matching Bootlin Power8 GCC 13.3/glibc 2.39 toolchain: the native preflight ELF was genuinely ELFv1 and both WindAOT probes ran, matching big-endian 64-bit expectations. This resolves the initial Zig ELFv2/libc ELFv1 mismatch without changing the collector or forcing an unsupported ABI. The default stack-frame guard passed on this compiler. Keep ELFv1 versus ELFv2 as a separate ABI trait.

## SPARC64 final experiment and SH4 diagnosis

* Restoring the matching upstream BDWGC 8.2.8 SPARC assembly resolved the two missing symbols. GCC 13.3/Bootlin glibc 2.39 and QEMU successfully ran both probes. The explicit `sparc64` RuntimePlatform export reported `linux-sparc64`, width 8 and Architecture -1; generic calls, interior-reference collection and wide arithmetic matched the big-endian Portability reference. The assembly is included only with the opt-in upstream GC; a Linux GNU-stack note ensures the resulting ELF requests an RW, not executable, stack (verified on both binaries).
* SH4's QEMU trace ends in the glibc context-save routine at `frchg`; a completely native program calling `getcontext` independently reproduced SIGILL. All three QEMU SH4 CPU variants failed the default collector startup. With BDWGC's existing `NO_GETCONTEXT` register-save fallback, the managed probe progressed through layout/byte order, RVA data and generic dispatch, but hung at the first collection and timed out after 120 seconds. No collector change or target support claim is made for SH4.

## Closing summary of the reference matrix

The following 15 of 20 named CPU/ABI variants reached at least a successful native WindAOT smoke probe: x64, x86, ARMv6, ARMv7, ARM64, RISC-V32, RISC-V64, LoongArch64, MIPS32 big-endian, MIPS32 little-endian, s390x, PPC32 big-endian, PPC64 big-endian (ELFv1), PPC64 little-endian, and SPARC64. The two experimental upstream-GC targets are LoongArch64 and SPARC64. The native x64 baseline used RuntimePlatform; the other entries have the paired portability/runtime checks described above. ARMv7 uses the existing arm32 target spelling. All are smoke experiments, not production platform certifications; in particular, the input implementation IL came from the Linux x64 BCL.

| Unverified target | Concrete blocker |
|---|---|
| ARMv5 | Always-lock-free runtime assumptions; native GCC probe works, 64-bit atomics are not lock-free. |
| LoongArch32 | No working glibc LA32 compiler/loader/QEMU combination in this lab. LA64 toolchains do not prove LA32 support. |
| MIPS64 big endian | Available vendor compiler selected N32 ELF32, not N64 ELF64; no matching N64 toolchain proof. |
| MIPS64 little endian | No validated N64 loader/sysroot in this environment; no conclusion about the emitted runtime. |
| SH4 | Native glibc getcontext faults in QEMU; existing GC fallback reaches the managed collection but stalls. |

The main branch should treat these as independent reference results. Full support also requires target-appropriate BCL IL, runtime/GC and interop regressions, and matching loader/libc ABI. Further platform expansion should not remove correctness checks or silently substitute unrelated BCL implementations to make smoke tests pass. Musl was intentionally deferred.
