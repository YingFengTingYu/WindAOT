# Linux musl (experimental)

Linux libc is a target dimension, not a host preference. Existing `--platform linux` exports use glibc. Choose `--linux-libc musl` (MSBuild: `WindAOTLinuxLibc=musl`) and a CPU for a separate `linux-musl-*` runtime pack. The portable Linux BCL layer is shared only after auditing the signed Microsoft packages' IL, metadata (ignoring MVID), resources and FieldRVA data. The native PAL and CoreLib remain target-specific. `--min-os` describes glibc's symbol-version baseline and cannot be used for musl; the ELF must use the musl dynamic loader and not depend on actual glibc libc versions (the narrow compiler-runtime version alias exception is documented below). This stage does not claim support for static linking or an arbitrary minimum musl version.

## Older musl deployment baseline

The [musl 1.2.0 compatibility experiment](legacy120/README.md) verifies the five original core cases on x64, i686, ARM64 and ARMv7 hard-float against exact upstream 1.2.0 libc with the pinned GCC support-library closure. All twenty configurations passed. The newer baseline for other targets is unchanged; RV32 and LoongArch64 were introduced in musl 1.2.5. This is a per-target verified libc baseline, not certification of an entire historical distribution or all kernel versions.

## Verified core matrix (current checkpoint)

All five core regressions (RuntimePlatform, BclAbi, Portability, LinuxFileTime64, UnixLibrary) have actually executed successfully on all eighteen introduced targets. Every listed case ran at least twice, independently verified against unchanged managed inputs and its target oracle. All eighteen Portability cases additionally verified both STW and incremental Unity GC collections. This does not mean the full .NET API surface or all old musl versions are validated.

| Target | Core matrix | Actual execution environment | Source runtime pack |
| --- | ---: | --- | --- |
| linux-musl-x64 | 5/5 | Alpine 3.21.3 native loader and QEMU | Locked source CoreLib + official musl PAL |
| linux-musl-arm64 | 5/5 | Bootlin musl QEMU user | Locked source CoreLib + official musl PAL |
| linux-musl-armv5 | 5/5 | ARMv7-compatible Linux kernel, QEMU system, exact ARMv5 soft-float musl | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-armv6 | 5/5 | ARMv7-compatible Linux kernel, QEMU system, exact ARMv6 soft-float executable | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-arm | 5/5 | Alpine 3.24 ARMv7 real Linux kernel, QEMU system | Locked source CoreLib + official musl PAL |
| linux-musl-x86 | 5/5 | Alpine 3.24 i386 real Linux kernel, QEMU system | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-riscv32 | 5/5 | Source-built unmodified Linux 6.12.60 RV32 guest, QEMU system | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-riscv64 | 5/5 | Bootlin musl QEMU user | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-s390x | 5/5 | Bootlin musl QEMU user | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-loongarch64 | 5/5 | musl-cross GCC QEMU user | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-mips32 | 5/5 | Source-built FPU-enabled Linux 6.6.93 Malta, QEMU system | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-mips32le | 5/5 | Debian 6.1 Malta MIPSel Linux kernel, QEMU system | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-mips64 | 5/5 | GCC musl QEMU user (N64, big-endian) | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-mips64le | 5/5 | GCC musl QEMU user (N64, little-endian) | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-ppc32 | 5/5 | Source-built Linux 6.6.93 PowerMac 750 QEMU system | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-ppc64 | 5/5 | Bootlin musl QEMU user (ELFv2 big-endian) | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-ppc64le | 5/5 | Bootlin musl QEMU user | Locked source CoreLib, builtin PAL (invariant subset) |
| linux-musl-sh4 | 5/5 | Real SH7751R R2D+ Linux 6.6.93, QEMU system, 64 MiB | Locked source CoreLib, builtin PAL (invariant subset) |

x64 also passed ThreadLocalValues, LoadMessages, standard named-culture ICU, and standard AUTO managed RSA/SHA. UnixSockets was environment-blocked at the stock CoreCLR oracle. SH4 completed experimental full guest verification in Phase 2; its earlier toolchain-only preflight is retained below.

The 32-bit full-kernel tests are intentional: both musl 1.2.5/1.2.6 and QEMU 7.2/10.0's user-mode main-thread stack query reproduce a timeout without any WindAOT code. The real guest kernel proves actual managed execution without weakening the collector.

## x64 initial checkpoint

- Microsoft `.NET 11.0.1` CoreCLR and NativeAOT musl x64 packages passed `dotnet nuget verify` against the already-pinned author certificate. The exact package SHA-512, managed inventory and native PAL SHA-256 values are in `src/WindAOT/Targets/net11.0.lock.json`.
- Compared `nativeaot.linux-x64` and `nativeaot.linux-musl-x64` with `tools/Bcl/Audit`: 180/180 portable IL candidates, no structural, IL, resource or field-data differences. The original glibc/common layer hashes were not changed.
- Source-built `linux-musl-x64` CoreLib SHA-256 `aaa9b8aa4f06b255961b24cbb24de67a727b4b84aadb0aea55456f30d4a831cb`, from locked `dotnet/runtime` `ee358105ac01d75539f3b08a5afd8230664af4ff`. `pack.py create` and `verify` both accepted 187 files in a single target, two-layer bundle.
- `evaluation/TargetProfiles` passed (including desktop, Android, Windows app, musl RID and wrong-libc parameter validation).
- Bootlin `x86-64--musl--stable-2024.02-1` GCC 12.3.0 archive SHA-256 `f54778c2e50c4aa990c4b74545bb7018dec12324b89f879981430f5411fd27db` matched its published checksum. An independent C++ smoke ELF used `/lib/ld-musl-x86_64.so.1`, needed `libc.so`, `libstdc++.so.6`, `libgcc_s.so.1`, no GLIBC version requirements, and ran both directly via the target loader and under QEMU. **This is a toolchain preflight, not a WindAOT application result.**
- `check_linux_musl.py` is the native verification driver. Native WindAOT execution and cross-architecture evidence will be appended only once verified.

Build a source bundle and tool (use the repository's pinned SDK/reference and linker as documented in `tools/Bcl/CoreLib/README.md`):

```
python3 tools/Bcl/CoreLib/build.py --targets linux-musl-x64 ...
python3 tools/Bcl/pack.py create --target linux-musl-x64 --cores <corelib-builds> --packages <nuget-cache> --out <pack>
python3 tools/Bcl/pack.py verify <pack>
windaot App.dll --platform linux --linux-libc musl --target x64 --runtime-pack <pack> --invariant-globalization true -o <project>
```

For a cross compiler, select CC/CXX from the musl toolchain, set `WINDAOT_TARGET=x64`, and build `<project>` with `-DCMAKE_TOOLCHAIN_FILE=<repo>/evaluation/linux-musl.cmake`. `check_linux_musl.py --help` documents the QEMU + sysroot + readelf inputs. Ordinary glibc Linux and Android targets remain unchanged.

## ARM64 / ARM32 target-pack checkpoint

Both Microsoft musl ARM64/ARM32 package pairs verified with the locked author certificate. The four-way IL comparison (Linux x64 glibc donor + musl x64/arm64/arm32) found **180/180 portable candidates with no semantic differences**. Fresh locked CoreLib hashes are `7873c295c6ef0ba179d80aa9f41be9ba5286fe6a1168a47ced3aa5acb18fa947` (arm64) and `b4b0e9054864dac3f116ec276ff9ff78274550673610d45eec6dd52ea0aeace2` (arm32). Source/official dual-target bundles passed; source CoreLib API comparisons matched 56,911 ARM64 and 56,748 ARM32 declarations. x64 API comparison matched 57,081 declarations. Native execution remains a separate check.

The generated musl project now includes `LinuxMuslToolchain.cmake`, with a matching `BUILD.md`. The evaluator checks the direct and transitive ELF dependencies against the selected target sysroot, including libc's dynamic loader alias (`libc.so` may be provided by `ld-musl` even when Alpine installs `libc.musl-<cpu>.so.1`).

For x64, the additional Alpine 3.21.3 official minirootfs is pinned by SHA-256 `1a694899e406ce55d32334c47ac0b2efb6c06d7e878102d1840892ad44cd5239`; the installed-package inventory initially contains musl and neither `gcompat` nor `libc6-compat`. Alpine-signed `libgcc-14.2.0-r4` (`8675867db77b5af11b88fd19186450333202d94cccd84a76a066dccd5b6e8cf1`) and `libstdc++-14.2.0-r4` (`5899f66390aba2ac908f0912fc62a49775830f523fa38fab406c1761821dfb07`) DSOs were extracted after `apk verify`. The C++ toolchain preflight also executed on this root's musl loader (native and QEMU) and its complete libc/GCC/C++ DSO closure had no GLIBC version requirements.

### Native toolchain admission and negative controls

Bootlin ARM64 and ARMv7 hard-float musl GCC 12.3.0 archives passed their official SHA-256 checksums and an independent C++ program ran under QEMU on each. The emitted loaders are `/lib/ld-musl-aarch64.so.1` and `/lib/ld-musl-armhf.so.1`. ARM64's libgcc_s supplies the historical `GLIBC_2.0` compatibility version for weak `__register_frame_info` / `__deregister_frame_info`; this is a compiler-runtime version label, **not a glibc libc dependency**. The deployment check permits that exact provider/version pair while rejecting other GLIBC imports and `libc.so.6`. All three musl toolchain ELF probes passed the new admission check, and a real glibc x64 ELF was rejected. The x64 native runtime itself compiled/linked under musl with Unity GC, zlib/Brotli/Zstd/MbedTLS/curl enabled (465/466 reported Ninja steps, final archive linked, exit 0).

Actual WindAOT CLI negative controls also passed: selecting the musl x64 target with a glibc source pack, or the glibc x64 target with a musl source pack, is rejected as a missing target instead of silently binding the wrong CoreLib. The first RuntimePlatform transpile reached 2,531 methods and generated C++ successfully, but an in-progress template addition was not copied by the initial MSBuild graph snapshot. The next tool build must include the relocatable musl template before final native verification.

### x86 and RISC-V64 source BCL checkpoint

Microsoft does not publish `Microsoft.NETCore.App.Runtime.linux-musl-x86` or `linux-musl-riscv64` nor the corresponding NativeAOT packs for the pinned 11.0.1 version (NuGet endpoints return 404). Therefore only the independently source-built CoreLib and the already-audited Linux BCL layer are admitted on these two targets. The CoreLib hashes are `17e49d9ec147ed9eab4e503a09104fad9726531353376ca8f3a2a1f90dc6beb7` (x86) and `45e0a5e78158f4544c56f01b85d417e5bda8ba2749351480e02b48b0613275d4` (riscv64); `CoreLib/verify.py` passed both, source bundle creation and verification accepted 187 files. These targets use `palMode=builtin`, so missing optional PAL capabilities are rejected explicitly. Start with invariant globalization and the portable subset; do not silently supply glibc archives. This is source BCL validation, not native execution evidence.

The updated tool build (top-level incremental build with all pre-existing dependencies unchanged) correctly exported RuntimePlatform as a complete C++11 project, including the relocatable musl toolchain and accurate BUILD.md. This actual project rejected both the host glibc compiler at configure time and an existing glibc native runtime archive of the same CPU (`Imported runtime libc '' does not match musl`). The existing glibc x64 deployment check continues to accept the glibc control ELF against its requested glibc 2.41 ceiling (actual highest GLIBC_2.34).

### First end-to-end x64 WindAOT result

`RuntimePlatform` is an unchanged frozen managed input (entry assembly SHA-256 `4e77de5ed64533fbb8a36097d06e76ad593109c481c45a24b6f51cad9be8b253`). The incremental-refreshed WindAOT tool at local source commit `7369342c65f22fb3a1e37ce82536f9d2a264e92b` exported 2,531 reachable methods and a complete C++11 project. GCC 12.3.0 compiled/linked a 3,472,064-byte stripped ELF (SHA-256 `8dd114c7888ba01e375198ae1b3b876e45b3f7f8c0b695d28c3c991df2cc7ebf`). It ran successfully twice under QEMU user mode using the pinned Alpine 3.21.3 musl root and once on the native CPU through that root's actual musl loader. Every exit was zero, output matched the target-specific oracle, including the app's original reflective `ProcessArchitecture`, `Environment.Is64BitProcess`, `IntPtr`/`UIntPtr` and invocation/OS-width assertions. `RUNTIME_IDENTIFIER=linux-musl-x64`, pointer width 8 and Linux OS predicate all matched. No test assertions were edited.

PT_INTERP is `/lib/ld-musl-x86_64.so.1`; DT_NEEDED is `libstdc++.so.6`, `libgcc_s.so.1`, `libc.so`. The actual native loader resolved the two C++ runtime libraries exclusively inside the pinned Alpine rootfs, and the recursive closure only contained the target musl loader and the signed Alpine GCC DSOs, with no glibc import versions. QEMU's loader-prefix mode is not a full chroot, so this is a real musl loader/user-space execution test, not a claim about kernel isolation. The input hashes, full target BCL/PAL provenance, ELF/dependency closure hashes and output are retained in [x64/RuntimePlatform.json](x64/RuntimePlatform.json) and [x64/RuntimePlatform.out](x64/RuntimePlatform.out). Other x64 and cross-architecture probes remain in progress.

### Additional actual x64 probes

- [UnixLibrary](x64/UnixLibrary.json): unchanged managed P/Invoke to libc getpid, NativeLibrary.Load("libc"), positive/negative export lookup and explicit relative-path rejection. Two QEMU and one native-musl CPU run matched the oracle. [Output](x64/UnixLibrary.out).
- [BclAbi](x64/BclAbi.json): unchanged managed ABI assertions and output matched on two QEMU and one native-musl CPU run (ptr=8, CLong=8, NFloat=8, little-endian). [Output](x64/BclAbi.out).

The independent Bootlin GCC 12.3.0 x86-i686 and riscv64-lp64d musl toolchains were verified against the published SHA-256 checksums `e9cfe8d65170dde92759e0e425c425c15439190711fdd66999cdb6f5551653a3` and `c4da17dfdf68ae67738d52645ae9d9dbf1c6c889ccf8aa501e96655b4ddb085d`. A standalone C++11 threaded preflight exited 0 under QEMU for each, reporting pointer/long widths 4/4 and 8/8 respectively. Their PT_INTERP are `/lib/ld-musl-i386.so.1` and `/lib/ld-musl-riscv64.so.1`, with DT_NEEDED limited to libstdc++.so.6, libgcc_s.so.1 and libc.so. These are toolchain controls, not yet actual WindAOT application passes.
- [Portability](x64/Portability.json): frozen managed app passed its layout, RVA, generic sharing, interior-pointer/root survival and wide-integer assertions. Two QEMU and one native CPU run matched. Explicit Unity GC 7.7.0 stop-the-world and incremental mode both produced the correct output and reported six collections. [Output](x64/Portability.out).

Both ARM64 and ARMv7 hard-float native runtime archives now compile successfully under musl with C++11 `-pedantic-errors` (465/466 Ninja steps logged, final static library link, exit 0), including the existing Unity GC, compression libraries and curl/MbedTLS. Each CMake export records `DN2CPP_RUNTIME_LIBC "musl"`. Actual application verification is in progress.
- [x64 LinuxFileTime64](x64/LinuxFileTime64.json): actual large-file and post-2038 timestamps passed through musl in both guest runs and the native CPU run.
- ARM64 actual managed probes: [RuntimePlatform](arm64/RuntimePlatform.json) and [BclAbi](arm64/BclAbi.json) passed two runs each using the verified Bootlin ARM64 musl sysroot. Actual ELF interpreter, full runtime-library closure and frozen inputs are in the reports. RuntimePlatform reported actual Arm64, linux-musl-arm64, process/system64 true, pointer width 8. BclAbi independently verified pointer/CLong/NFloat 8, little-endian.

ARM32 native RuntimePlatform export and link succeeded and `readelf` confirmed ARM ELF32 hard-float, musl loader, target-library closure; the initial QEMU 10.0.13 guest invocation timed out. A standalone C program calling only `pthread_getattr_np(pthread_self(), &attr)` against the same Bootlin musl 1.2.5 sysroot independently reproduced the timeout and repeated `mremap(...,4096,8192,0,...) = -1 ENOMEM` on descending pages before any output. The [minimal control](arm32/stack-probe.c) links no WindAOT or GC. QEMU's default and Cortex-A15 model timed out; `-R 0` also timed out; 1G/2G/3G address reservation triggered QEMU's internal page_set_flags assertion. This is evidence of a musl/QEMU stack-discovery interaction, not yet evidence of a WindAOT defect or a successful ARM32 run. No runtime GC code was altered to bypass this. Further testing with a newer verified musl userspace is underway.

### x64 and ARM64 core regression matrix

x64 also passed [ThreadLocalValues](x64/ThreadLocalValues.json) (factory values, thread exit, snapshots, disposal and retry) and [LoadMessages](x64/LoadMessages.json) (resource/exception text). Seven of the eight requested basic probes passed two QEMU runs plus execution on the native CPU through the actual Alpine musl loader. The eighth, UnixSockets, was blocked before export: the stock host CoreCLR oracle itself received `SocketException (13): Permission denied` creating a Unix socket for NamedPipeServerStream. It is classified environment-blocked, not a WindAOT failure or pass.

ARM64 completed all five requested basic probes: RuntimePlatform, BclAbi, [Portability](arm64/Portability.json) (Unity GC 7.7.0 STW and incremental both six collections), [LinuxFileTime64](arm64/LinuxFileTime64.json), and [UnixLibrary](arm64/UnixLibrary.json). These are actual GCC-linked musl ELF executions, two QEMU runs each, not just static or toolchain probes.

### ARM32 real Linux kernel execution and root-discovery repair

The independent `pthread_getattr_np` test also timed out using Alpine 3.24 musl 1.2.6 under QEMU user mode, and Debian QEMU 7.2.22 with the toolchain's musl 1.2.5. The i386 independent control times out under QEMU user mode too; this particular host kernel rejects native i386 ELF execution. Instead, we booted an **offline full-system QEMU Cortex-A15 VM** (TCG, no network adapter, no host changes) with genuine Linux 6.18.71 and Alpine 3.24.0 ARMv7. The independent control returned status 0 immediately under the actual guest kernel. The old WindAOT ELF then aborted with `Wrong DATASTART/END pair`, a separate genuine runtime issue hidden by the syscall-emulator timeout.

Both vendored collectors' historical ARM32/i386 (and another old ELF port) fallback assumes that `__environ` is located in the main executable's CRT segment. Musl's `__environ` belongs to libc, so this can produce a data start outside the executable. For **musl targets only**, CMake now defines `GC_WIND_MUSL` and selects the existing ELF data-start discovery path, which already handles WindAOT's explicit image roots (`GC_no_dls`). glibc and every other existing target retain identical branches. No test assertion was changed. The same frozen ARM32 RuntimePlatform assembly, relinked with this repair, passed twice inside the real guest kernel. [Result](arm32/RuntimePlatform.json), [output](arm32/RuntimePlatform.out), [system evidence](arm32/system-results.json). The new `check_linux_musl.py --link-only` mode distinguishes native-link evidence from actual execution, and `check_linux_musl_vm.py` builds a disposable offline initramfs, runs the real guest ELF and compares exact serial-captured outputs and GC statistics.

Verified guest inputs: official Alpine ARMv7 minirootfs SHA-256 `5c9dfc23aa0763b49a67f7f30051045301f4aecd44c86752f1b792a708713aaa`; Alpine-signed `linux-virt-6.18.71-r0` SHA-256 `a8ec700320befcd8cfe69a2e77b66fdbddab270eae3fb2aa0832e092220e8a6c`, `libgcc-15.2.0-r5` `70aa586717f20bf57f80c06d454712095964261c02c92f8d3a120a0aecd05934` and `libstdc++-15.2.0-r5` `c57f103f92812e2c6c8fb81ffa61df3dcb08a49917a2284aff64bddeade6f310`. QEMU 10.0.13 system package and dependencies were verified against the Debian archive-signed trixie metadata. The guest contains no gcompat/libc6-compat or managed runtime, and the real guest loader resolves the entire ELF dependency closure to ARMv7 musl and GCC DSOs.

The identical musl-only root-discovery fix also passed two actual i386 RuntimePlatform runs in a full offline QEMU i386 Linux 6.18.71 / Alpine 3.24.0 guest, after the independent stack control confirmed real kernel stack discovery. The guest loader identified `/lib/ld-musl-i386.so.1` and exclusively target libraries; the unchanged managed program reported X86, 32-bit process/system, width 4 and linux-musl-x86. [Result](x86/RuntimePlatform.json), [output](x86/RuntimePlatform.out), [system evidence](x86/system-results.json). The source-built x86 pack uses builtin PAL (there is no official Microsoft musl x86 pack for this pinned version).

The standard x64 non-invariant configuration also passed [AlternateCulture](x64/AlternateCulture.json) on two QEMU runs and the native CPU through the actual Alpine loader. This uses the pinned musl globalization PAL and signed Alpine ICU 74.2 native libraries/data; named alternate cultures, culture identity, separators, read-only/lifecycle and invalid-culture cases are unchanged. [Output](x64/AlternateCulture.out). Default RSA/SHA validation is being rerun with the correct OpenSSL PAL configuration: the previously reused standalone native runtime was appropriately rejected because it was built without that program-specific PAL archive.

### RISC-V64 actual application and data-start contract

RISC-V64's complete C++11 runtime built successfully. The first actual managed RuntimePlatform export compiled, but linking exposed a related historical collector assumption: RISC-V's Linux branch strongly referenced `__data_start`, which the Bootlin musl CRT does not define. Extend the existing Android ELF data-start discovery condition to `GC_WIND_MUSL` as well, in both collector trees. This does not alter the glibc or Android branches. Relinked the unchanged frozen managed app; it passed two QEMU runs, plus an independently verified guest-loader trace and complete target musl DSO closure. [RISC-V64 evidence](riscv64/RuntimePlatform.json), [output](riscv64/RuntimePlatform.out). The actual program reported RiscV64, 64-bit process/system, width 8 and linux-musl-riscv64. This is the fifth musl architecture with proven end-to-end managed execution.

Both 32-bit true-kernel guests also independently passed the BCL ABI probe twice: [ARM32](arm32/BclAbi.json) and [i386](x86/BclAbi.json) verified pointer/CLong/NFloat widths 4, little-endian and all original managed assertions. Remaining GC/file-time/PInvoke probes are running with the same inputs.

The ARM32 and x86 offline Linux kernel guests have also passed [Portability ARM32](arm32/Portability.json) / [Portability x86](x86/Portability.json) (both Unity GC stop-the-world and incremental each logged six collections with the exact expected output) and [LinuxFileTime64 ARM32](arm32/LinuxFileTime64.json) / [LinuxFileTime64 x86](x86/LinuxFileTime64.json) (actual large files and post-2038 timestamps). Each regular case ran twice. RISC-V64 [BclAbi](riscv64/BclAbi.json) passed two actual musl QEMU runs (pointer/CLong/NFloat 8, little-endian). The BCL/GC results above are distinct from toolchain-only preflights.

ARM32 and i386 now each passed all five basic probes in actual offline Linux guest kernels. The final [ARM32 UnixLibrary](arm32/UnixLibrary.json) / [i386 UnixLibrary](x86/UnixLibrary.json) runs verified managed P/Invoke to musl libc, NativeLibrary.Load, positive/negative export lookup and explicit path rejection. RISC-V64 [Portability](riscv64/Portability.json) also passed, with verified explicit GC stop-the-world and incremental collection statistics.

x64 standard (non-invariant) AUTO cryptography also passed [UnixCrypto](x64/UnixCrypto.json) on the signed Alpine 3.21.3 musl root, twice with QEMU plus one native CPU run through the actual loader. The generated project was rebuilt with its requested locked musl OpenSSL PAL rather than importing an incompatible standalone runtime. Original SHA256 and IncrementalHash results, RSA-2048 ephemeral key/signature/SPKI import/export, valid signature verification and tampered-message rejection all passed. [Output](x64/UnixCrypto.out). This confirms actual managed default crypto with system OpenSSL present, not every algorithm/TLS feature or every crypto provider. The ELF dependency closure proves the emitted executable itself has no mandatory glibc library dependency.

RISC-V64 [LinuxFileTime64](riscv64/LinuxFileTime64.json) passed two actual musl QEMU runs (large file and post-2038 timestamp), leaving only its UnixLibrary regression in progress.

### Phase 1 SH4 exploratory toolchain preflight (historical)

The official Bootlin `sh-sh4--musl--stable-2025.08-1.tar.xz` SHA-256 `cd08c2335b4676c3f51a8dd3b1b43cb02a8148b5c118b9c439f481ddb51bacf6` was independently verified. GCC 14.3.0 compiled a standalone C++11 [worker thread/atomic control](sh4-preflight/thread-atomic.cpp), linked with libatomic. The SH little-endian ELF32 has interpreter `/lib/ld-musl-sh.so.1` and ran on qemu-sh4/sh7750r, exit 0: 4-byte pointer/long, concurrent exact 2000/4000 atomic results, atomic32 lock-free / atomic64 not lock-free, worker pthread stack query successful. [Raw output](sh4-preflight/thread-atomic.out). The standalone main-thread stack control used for ARM32/i386 timed out on QEMU SH4 too. The executable's `GLIBC_2.2` version need is solely from libgcc_s.so.1, for its weak `__register_frame_info` / `__deregister_frame_info` symbols; it does not import glibc libc. At this initial checkpoint no support selector, checker exception, BCL lock or runtime claim had been added for SH4. This is the earlier toolchain-only exploratory result; see the later Phase 2 full guest validation below.

RISC-V64 [UnixLibrary](riscv64/UnixLibrary.json) completed the five-case matrix with two actual guest executions of the original managed libc import and NativeLibrary lookup assertions. [Output](riscv64/UnixLibrary.out). All five target architectures are now verified for this core matrix; the optional portable crypto and default-glibc final check remain separate.

### Final default glibc regression control

After both musl-only collector changes, rebuilt the actual frozen RuntimePlatform application from the final CLI source on the native glibc x64 host, using the original Linux CLI command *without* `--linux-libc`. Its source-backed glibc BCL, nonexperimental profile `linux-x64`, Release ELF with `/lib64/ld-linux-x86-64.so.2`, and output/exit status on two native CPU executions all matched. Its actual CMake build rules contain no `GC_WIND_MUSL` definition and the usual `libc.so.6` dependencies remain correct. [Evidence](glibc-control/RuntimePlatform.json), [output](glibc-control/RuntimePlatform.out). This verifies the unchanged default Linux glibc selection and core app behavior on the tested host, not every earlier glibc version or architecture.

### Portable Mbed TLS-backed managed cryptography

The unchanged UnixCrypto managed input was also exported and built with the final CLI using `--crypto-backend portable --invariant-globalization true`. The Bootlin x64 musl sysroot has no libssl/libcrypto DSOs. All original SHA256/IncrementalHash and ephemeral RSA signature/verification/tamper assertions passed twice under QEMU and once on the native CPU through the actual musl loader. The generated policy is `provider=mbedtls`; the actual native executable requires only musl and its C++ compiler-runtime libraries (no OpenSSL nor glibc dependency). [Evidence](x64/UnixCrypto-portable.json), [output](x64/UnixCrypto-portable.out). Exact generated policies and globalization selection are included in both crypto reports. This configuration did not select a TLS provider, so its manifest specifies `chainPal=unavailable`, `sslStreamPal=unavailable`, `nativeTls=unavailable`. It validates portable cryptographic primitives, not a full TLS/X509/SslStream handshake. The explicit Mbed TLS handshake suite is separate and is not claimed passed on musl here.

**Completed verification:** 25/25 core managed probe configurations across 5 architectures, with explicit STW/incremental Unity GC checks on every target. Additional x64 ThreadLocalValues, LoadMessages, standard named-culture, AUTO/system RSA/SHA and portable/Mbed TLS RSA/SHA configurations passed; x64 also ran each on the native CPU using the real target musl loader. One UnixSockets test was blocked before WindAOT conversion by the host's CoreCLR socket permission error. Default glibc x64 remained independently verified. SH4 was not yet admitted at this first checkpoint. See Phase 2 for its actual later validation. No decision on a minimum musl version or static musl linking is implied.

## Phase 2: actual managed TLS and static-link feasibility (x64)

Used the existing, **unchanged** `evaluation/PortableTLS/Managed/Fixtures`,
`Probe`, and `check_wire.py`: .NET 11.0.1 local stock runtime builds the
disposable certificates and the input assembly; WindAOT emits 8,873 reachable
methods in 19 C++ translation units with
`--platform linux --linux-libc musl --target x64 --crypto-backend portable
--tls-provider mbedtls --invariant-globalization true` and the locked source
pack. GCC 12.3.0 musl builds the Release app. The generated crypto, chain,
SslStream and native TLS policy are all Mbed TLS. No original assertions or
fixtures changed. No network ports, test roots installed in a trust store, or
external services; anonymous pipes carry actual encrypted TLS records.

The native CPU used the real Alpine 3.21.3 musl loader. Direct and transitive
ELF dependencies are recorded in [summary.json](x64-tls/summary.json): musl,
libstdc++ and libgcc only, no glibc or mandatory OpenSSL DSO.

- X509Chain checks: **27/27** ([log](x64-tls/chain.err)).
- TLS unsupported-policy admission, cancellation and transport checks:
  **27/27** ([log](x64-tls/policy.err)).
- RSA and EC key identity/import/export checks: **4/4** ([log](x64-tls/keys.err)).
- TLS 1.2 and 1.3, RSA and EC, sync/async, stock client/native server,
  native client/stock server, and native/native: **24/24** actual authenticated
  handshakes, payload and close_notify ([log](x64-tls/wire-positive.log)).
  Stock/stock positive control was 8/8.
- Full strict wire harness: **92/112**, including all 40 native-client/stock-server
  and all 40 native-native cases. The remaining 20 are stock-client/native-server
  name/root/expired cases where both processes exit 0, the stock client asserts
  certificate rejection and the native server asserts the peer ended the
  handshake, but Linux CoreCLR's outer exception Message is only
  "Authentication failed, see inner exception." The original harness demands
  detailed reason tokens. Stock/stock negative controls reproduce that same
  diagnostic mismatch (strict 8/32, all 24 negatives rejected but missing the
  expected outer-message token; [control log](x64-tls/wire-stock-all.log)). We neither weaken the test nor mark these 20 as complete
  harness passes. [Full log](x64-tls/wire-all.log).
  All 24 positive wire cases passed independently; native-client strict
  negative checks included the exact certificate status flags.

### Fully static musl feasibility, not a default or admitted product mode

Reused the exact generated Release objects and static libraries from the
verified dynamic program, adding only GCC `-static` for an independently named
experimental ELF. See [link method](x64-tls/static-link-method.txt) and
[readelf](x64-tls/static-elf.txt). The ELF has **no PT_INTERP, DT_NEEDED, dynamic
section or version requirements**, and a nonexecutable stack. Actual direct CPU
execution of that static ELF passed 27 chain checks, four key checks, and
24/24 positive cross-provider/dual-native wire tests
([log](x64-tls/wire-static-positive.log)). This proves feasibility for this
explicit portable, invariant, x64 application; not full static application
compatibility. Runtime dynamic library loading, arbitrarily chosen .so P/Invoke,
system OpenSSL or ICU/other DSO providers cannot be assumed available in a
static musl process. The normal product deployment checker still requires
dynamic musl and static linking has not been enabled as a product mode. A
future opt-in must validate compatible provider/feature selections and preserve
the behavior of default dynamic musl; never silently change the export from
glibc or dynamic musl to static.


## Phase 2: s390x (big-endian LP64)

Bootlin `s390x-z13--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, verified archive SHA256 `23f536ff2bf1a9d3b93210465471996bc7c918fbb5702a277d8e1e42ffab8559`. The independent C++11 worker/atomic and standalone main-thread pthread stack probes executed successfully using QEMU. Original exact output in [thread-atomic.out](s390x/thread-atomic.out) and [stack-probe.out](s390x/stack-probe.out). The target ELF uses `/lib/ld-musl-s390x.so.1`; libgcc_s provides the historical GLIBC_2.2 weak frame-registration version label (only `__register_frame_info` and `__deregister_frame_info` in the preflight and libstdc++). This is not a glibc libc dependency. The checker admits that compiler-runtime label **only for s390x** and still rejects a real glibc x64 ELF.

The source-built CoreLib, 1,859 source files against the locked .NET 11.0.1 inputs and target metadata, verified SHA256 `3d14f9d4feb540ffed8024551931e2072595832fedb17cefc5d4ae4ade04e30d`; [receipt](s390x/corelib.json). Created and verified the 184-file builtin-PAL, two-layer source pack. The CLI wrong-pack control rejects selecting the original glibc-only pack for s390x musl. Invariant, builtin PAL subset; no claim of a complete official PAL.

The first real application linked but [aborted](s390x/pre-fix.err) because the vendored S390 collector branches assume the weak symbol `__data_start` denotes the executable start. Musl's CRT need not export it. For **GC_WIND_MUSL only**, select the existing ELF data-start discovery path in both collectors, retaining explicit image-root handling and leaving glibc untouched. Relinking the original frozen input immediately fixed the failure, then a fresh CLI export of each input through the same verified runtime archive passed:

| Test | Guest executions | Evidence |
| --- | ---: | --- |
| RuntimePlatform | 2/2 | [ELF and output](s390x/RuntimePlatform.json) |
| BclAbi | 2/2 | [64-bit ptr/CLong/NFloat, big endian](s390x/BclAbi.json) |
| Portability | 2/2, plus 2 GC modes | [layout/GC evidence](s390x/Portability.json) |
| LinuxFileTime64 | 2/2 | [actual large-file/time64](s390x/LinuxFileTime64.json) |
| UnixLibrary | 2/2 | [real musl libc P/Invoke and NativeLibrary](s390x/UnixLibrary.json) |

Both GC modes explicitly logged Unity collectors 7.7.0, six collections each ([STW](s390x/GC-stop-the-world.err), [incremental](s390x/GC-incremental.err)). All original assertions, ELF interpreter/needed/closure checks and exact frozen input digest checks retained. Musl input-reuse harness now accepts its own prior report schema without weakening the full inventory check. Core matrix is now **30/30 across six actual Linux musl targets** (first-stage 25 preserved, new s390x 5). 


## Phase 2: PPC64LE (little-endian LP64, ELFv2)

Bootlin `powerpc64le-power8--musl--stable-2025.08-1` GCC 14.3.0 / musl 1.2.5, archive SHA256 `c32887d632e86da99a1c4efcc4358aa803b89d0d9651df65fb9d241c8edcd6cc`. Standalone [thread/atomic](ppc64le/thread-atomic.out) and [main stack](ppc64le/stack-probe.out) native controls passed under QEMU. ELF64 little-endian, e_flags low ABI bits 2 (ELFv2), `/lib/ld-musl-powerpc64le.so.1`; the GCC frame-registration alias GLIBC_2.0 is already covered by the existing narrow compiler-runtime exception. Source-built and audited CoreLib SHA256 `3e2cb0d79a086e4ee4b17abf39426d6ea1a847f8afb22a883564b6983bbfbd89` ([receipt](ppc64le/corelib.json)); 184-file independent builtin-PAL pack verified. No collector change was needed (PowerPC's existing ELF data-start selection is correct). Invariant, builtin PAL subset only.

Five unchanged real managed applications independently passed twice each: [RuntimePlatform](ppc64le/RuntimePlatform.json), [BclAbi](ppc64le/BclAbi.json) (64-bit pointer/C long/NFloat, little endian), [Portability](ppc64le/Portability.json) ([STW](ppc64le/GC-stop-the-world.err) and [incremental](ppc64le/GC-incremental.err) both Unity GC 7.7.0 with six actual collections), [LinuxFileTime64](ppc64le/LinuxFileTime64.json), [UnixLibrary](ppc64le/UnixLibrary.json). Native images and transitive dependency closure are all musl; the original glibc pack cannot be selected for this musl target. **35/35** basic test configurations across seven actual musl architectures.


## Phase 2: PPC64 (big-endian LP64, ELFv2)

Bootlin `powerpc64-power8--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, archive SHA256 `37b16e86732696c6d30f4ac41ac6e279567ed1014c05dc44899600a9c8ada8ab`. Independent [thread/atomic](ppc64/thread-atomic.out) and [main stack](ppc64/stack-probe.out) controls passed under QEMU. Big-endian musl uses **ELFv2**, unlike the existing big-endian glibc ELFv1 target. The ABI profile, compiler macro check and ELF flag check enforce this distinction for musl, preserving the original glibc policy. The old glibc image was independently rejected as musl. Source-built and verified CoreLib SHA256 `1725ef6b1ed8e6fda375a34fa8dbf3f8b686d74c683d48da7a1093ec680b95df` ([receipt](ppc64/corelib.json)); 184-file builtin-PAL pack verified.

Five managed applications passed twice each: [RuntimePlatform](ppc64/RuntimePlatform.json), [BclAbi](ppc64/BclAbi.json) (64-bit pointer/C long/NFloat, big endian), [Portability](ppc64/Portability.json) ([STW](ppc64/GC-stop-the-world.err) and [incremental](ppc64/GC-incremental.err) both six actual Unity GC collections), [LinuxFileTime64](ppc64/LinuxFileTime64.json), [UnixLibrary](ppc64/UnixLibrary.json). Exact original frozen inputs, target oracle, interpreter and dependency closure were checked. Invariant builtin PAL subset only. **40/40** basic configurations across eight actual musl architectures.


## Phase 2: LoongArch64 (little-endian LP64D)

Loong64 cross-tools 20260519 musl GCC 14.3.0 / musl 1.2.5, archive SHA256 `5a9dcc249f824d23da32b386323d5a6e6208b6dc98d7190aa0e0ad5fcec7822a`. Independent [thread/atomic](loongarch64/thread-atomic.out) and [main stack](loongarch64/stack-probe.out) controls passed under QEMU. ELF64 little-endian double-float OBJ-v1, `/lib/ld-musl-loongarch64.so.1`. Locked source CoreLib SHA256 `ff59d4932ea6b7cf85456cbd24bb7ce643256c809b6bea5b2b1f176c653b78e6` ([receipt](loongarch64/corelib.json)); 184-file builtin-PAL pack verified. The initial managed application [aborted](loongarch64/pre-fix.err) because both collectors assumed the CRT provided the weak `__data_start` symbol. The musl-only path now selects the existing ELF data-start discovery; the original glibc policy is unchanged.

All five managed applications passed twice each after fresh CLI exports using the corrected runtime archive: [RuntimePlatform](loongarch64/RuntimePlatform.json), [BclAbi](loongarch64/BclAbi.json), [Portability](loongarch64/Portability.json) ([STW](loongarch64/GC-stop-the-world.err) and [incremental](loongarch64/GC-incremental.err), six actual Unity GC collections each), [LinuxFileTime64](loongarch64/LinuxFileTime64.json), [UnixLibrary](loongarch64/UnixLibrary.json). Immutable inputs, target oracle, actual ELF and complete dependency closure were checked; no actual glibc dependency. Invariant builtin PAL subset only. **45/45** basic test configurations across nine actual musl architectures.


## Phase 2: ARMv5 (little-endian EABI5 soft-float)

Bootlin `armv5-eabi--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, verified archive SHA256 `8cdb4ad70c6b5a66427fa3315fe3ddde1c19c90232674dec59045e04d2a36cf1`. The existing ARMv5 lock-free word operations previously admitted only glibc or Bionic. GCC in this verified musl toolchain lowers `__sync_fetch_and_add_4` to a retry loop around the Linux kuser_cmpxchg entry at 0xffff0fc0, not a mutex-backed implementation. Publish the explicit musl target contract to runtime consumers and reuse the same ARMv5 aligned-word implementation. The unchanged lock-free/layout assertions are retained. Independent [atomic.cpp](armv5/atomic.cpp) ran on QEMU ARM926 and completed two-worker 20,000 increments and pointer exchange ([output](armv5/atomic.out)).

The independent [main-thread stack probe](armv5/stack.c) timed out under user-mode QEMU also without WindAOT, but passed in an actual Linux 6.18.71 ARMv7-compatible guest ([output](armv5/stack-probe.out)). The guest shell is stock Alpine hard-float BusyBox with its own separate libc SONAME; the tested executables load only the exact soft-float ARMv5 interpreter and library closure from the verified toolchain, not the shell's hard-float libc. ELF32 EABI5, Tag_CPU_arch v5TE/v5TEJ, soft-float flags and full dependency closure checked. Source-built and audited CoreLib SHA256 `a5efe49570f9843cec7e2001060e83b4c91f335d9d66e5414cf305f2f94388fe` ([receipt](armv5/corelib.json)); 184-file builtin-PAL pack verified.

Five freshly exported unchanged managed applications passed twice each in the full guest: [RuntimePlatform](armv5/RuntimePlatform.json), [BclAbi](armv5/BclAbi.json), [Portability](armv5/Portability.json) ([STW](armv5/GC-stop-the-world.err) and [incremental](armv5/GC-incremental.err), six actual Unity GC collections each), [LinuxFileTime64](armv5/LinuxFileTime64.json), [UnixLibrary](armv5/UnixLibrary.json). [Serial record](armv5/serial.log). Native ARM926 atomic control plus actual managed ELF execution on a compatible ARMv7 full kernel proves this soft-float target on that guest, not on physical ARMv5 hardware or ancient kernels. **50/50** basic test configurations across ten actual musl targets.


## Phase 2: ARMv6 (little-endian EABI5 soft-float)

Same checksum-verified Bootlin soft-float toolchain as ARMv5 with `CFLAGS=CXXFLAGS="-march=armv6 -mfloat-abi=soft"`; ARMv5-compatible musl/libstdc++ dependencies are valid on ARMv6. Independent [word atomic probe](armv6/atomic.out) used the original [probe source](armv5/atomic.cpp), real QEMU ARM1176, two-worker 20,000 increments and pointer exchange. GCC reports always-lock-free pointer/int atomics at ARMv6, so no ARMv5 helper exception is applied. ELF32 EABI5, CPU attribute v6, soft-float ABI, `/lib/ld-musl-arm.so.1`. Locked source CoreLib SHA256 `bf8d1b2fa23a37ff2db6e14255def8652e2b8a71d73605e90543a59ee340c56a` ([receipt](armv6/corelib.json)); verified 184-file builtin-PAL pack.

All five unchanged managed test applications passed twice each in the actual Linux 6.18.71 ARMv7-compatible guest: [RuntimePlatform](armv6/RuntimePlatform.json), [BclAbi](armv6/BclAbi.json), [Portability](armv6/Portability.json) ([STW](armv6/GC-stop-the-world.err), [incremental](armv6/GC-incremental.err), six actual Unity GC collections each), [LinuxFileTime64](armv6/LinuxFileTime64.json), [UnixLibrary](armv6/UnixLibrary.json). RuntimePlatform correctly identifies the process as Armv6 and the separate ARMv7 Linux kernel as Arm. The system-mode harness records the distinct, predetermined kernel oracle, verifies the kernel's uname, and retains the original link-only digest. No managed assertion or input was changed. [Serial record](armv6/serial.log). No claim of actual physical ARMv6 hardware validation. **55/55** basic test configurations across eleven actual musl targets.


## Phase 2: MIPS64 (big-endian N64 hard-float)

Cross-tools musl-cross 20250929 GCC 15.2.0 / musl 1.2.5 toolchain `mips64-unknown-linux-musl`, archive SHA256 `2094bcee79a7538df552612be3b2280edb3ec731ffa29ae45c0df59a69c4dde4`. Independent [two-worker atomic](mips64/atomic.out) and [main stack](mips64/stack-probe.out) probes actually executed under QEMU. ELF64 big-endian MIPS3, N64 double-precision hard-float (not N32), `/lib/ld-musl-mips64.so.1`, compiler-runtime-only GLIBC_2.0 alias covered by the existing narrow exception. Locked source CoreLib SHA256 `2dc63e225a0220a3efc2968d65abda558f8304b05f3b91cf2c0a6b4444cac66d` ([receipt](mips64/corelib.json)), 184-file builtin-PAL pack verified.

First actual managed executable [aborted](mips64/pre-fix.err) with Wrong DATASTART/END pair. For musl alone, both collectors now use their existing ELF data-start discovery and Linux stack-bottom discovery instead of the weak glibc CRT symbol and historical fixed stack address. Original glibc behavior retained. Five fresh CLI-exported managed applications passed twice each: [RuntimePlatform](mips64/RuntimePlatform.json), [BclAbi](mips64/BclAbi.json) (64-bit pointer/C long/NFloat, big endian), [Portability](mips64/Portability.json) ([STW](mips64/GC-stop-the-world.err) and [incremental](mips64/GC-incremental.err), six collections each), [LinuxFileTime64](mips64/LinuxFileTime64.json), [UnixLibrary](mips64/UnixLibrary.json). Exact target ELF, closure and frozen inputs verified. Invariant builtin PAL subset only. **60/60** core test configurations across twelve actual musl targets.


## Phase 2: MIPS64LE (little-endian N64 hard-float)

Cross-tools musl-cross 20250929 GCC 15.2.0 / musl 1.2.5 toolchain `mips64el-unknown-linux-musl`, archive SHA256 `e96ceb131679bc2bbbda8deb66373ced8d41f740cecb2b29ae2dfac5539967f8`. Independent [two-worker atomic](mips64le/atomic.out) and [main stack](mips64le/stack-probe.out) probes actually executed under QEMU. ELF64 little-endian MIPS3, N64 double-precision hard-float, `/lib/ld-musl-mips64el.so.1`. Locked source CoreLib SHA256 `4d7f42e92608a1da8b10717609820113ccc410a26498701f0ee44b67a46f187a` ([receipt](mips64le/corelib.json)), 184-file builtin-PAL pack verified. No additional collector change was required after the generic musl MIPS fix.

Five original managed applications passed twice each on the first runs: [RuntimePlatform](mips64le/RuntimePlatform.json), [BclAbi](mips64le/BclAbi.json) (64-bit pointer/C long/NFloat, little endian), [Portability](mips64le/Portability.json) ([STW](mips64le/GC-stop-the-world.err) and [incremental](mips64le/GC-incremental.err), six Unity GC collections each), [LinuxFileTime64](mips64le/LinuxFileTime64.json), [UnixLibrary](mips64le/UnixLibrary.json). Frozen inputs and target ELF/complete dynamic dependency closure verified. Invariant builtin PAL subset only. **65/65** core test configurations across thirteen actual musl targets.


## Phase 2: MIPS32LE (little-endian O32 hard-float)

Bootlin `mips32el--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, archive SHA256 `12a5e2f50b94b5c619730914db380ce9679798fb3c7460a40d480f77bb50628f`. ELF32 little-endian MIPS32 O32 hard-float (Any FPU), `/lib/ld-musl-mipsel.so.1`. Independent [two-worker atomic](mips32le/atomic.out) passed in QEMU user, but main-thread stack timed out. Verified actual [stack and atomic](mips32le/stack-and-atomic-guest.log) in a full offline Malta Linux 6.1.176 kernel guest.

The full-system kernel and static shell were downloaded only after verifying Debian's signed Bookworm package index and checksums: `linux-image-6.1.0-50-4kc-malta_6.1.176-1_mipsel.deb` SHA256 `7814a3e09dcd75835963be7beeea8e01d8b7db5edcd4dc91e6a2fc1e1b380168`; `busybox-static_1.35.0-4+deb12u1+b1_mipsel.deb` SHA256 `3d154a0681a75938b7c27f2bd40625852d37471fb768c98ea3c98019111d1352`. The control shell is statically linked (no interpreter/DT_NEEDED); it does not supply libc to tested processes. Every tested dynamic executable and its complete closure use only the exact musl cross-toolchain libraries. QEMU 10.0.13 from signed Debian trixie index (`qemu-system-mips` package SHA256 `28c12764664e99e37ab23e31c80857137e9e0f66b266ca35df195f5f6f6eb6a4`). No network interface attached. Target CoreLib SHA256 `eedc8ff3acf24ea4a8dc081bb58e579fa6876ac3fd281da04ae9a5f36f659340` ([receipt](mips32le/corelib.json)), verified 184-file builtin-PAL pack.

All five freshly exported original managed regressions actually passed twice: [RuntimePlatform](mips32le/RuntimePlatform.json), [BclAbi](mips32le/BclAbi.json) (32-bit pointer/C long/NFloat, little endian), [Portability](mips32le/Portability.json) ([STW](mips32le/GC-stop-the-world.err), [incremental](mips32le/GC-incremental.err), six Unity GC collections each), [LinuxFileTime64](mips32le/LinuxFileTime64.json), [UnixLibrary](mips32le/UnixLibrary.json). [Guest serial](mips32le/serial.log). No additional collector change needed. **70/70** basic configurations across fourteen actual musl targets.


## Phase 2: MIPS32 (big-endian O32 hard-float)

Bootlin `mips32--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, archive SHA256 `35b434d3ae1a46065d9e37de56b71bcf0e72bcda652f96d185e51dbea7ef045c`. ELF32 big-endian MIPS32 O32 hard-float, `/lib/ld-musl-mips.so.1`. Independent [atomic control](mips32/atomic.out) passed in QEMU user, while main-thread stack timed out. The official OpenWrt Malta 24.10.2 Linux 6.6.93 image independently [failed hard-float static BusyBox with SIGILL](mips32/openwrt-hardfloat-control-failure.log); this was not counted as a WindAOT failure or a supported hard-float guest.

Built an independent standard Malta Linux 6.6.93 kernel from the official source archive `https://cdn.kernel.org/pub/linux/kernel/v6.x/linux-6.6.93.tar.xz`, verified SHA256 `0d79ff359635e9f009f1e330deed5f3aefd8c452b80660bffdc504b877797719`. Started from `make ARCH=mips malta_defconfig`, selected big endian, MIPS_FP_SUPPORT, 4K pages, BLK_DEV_INITRD, RD_GZIP and devtmpfs; the exact configuration is [kernel.config](mips32/kernel.config). Cross-compiled with the Bootlin MIPS GCC above using `make ARCH=mips CROSS_COMPILE=<toolchain-prefix> -j6 vmlinux`. Kernel ELF SHA256 `03e87485b6a2765eaa60ebbf516fdd3c152f281b74ef22cd59f6d7184805ec76`. The static orchestration BusyBox was built from checksum-verified source 1.37.0 (`3311dff32e746499f4df0d5df04d7eb396382d7e108bb9250e7b519b837043a4`), [busybox.config](mips32/busybox.config), using the same musl toolchain. No dynamic glibc or compatibility layer was installed. Independent [stack and atomic guest controls](mips32/stack-and-atomic-guest.log) both passed.

Locked CoreLib SHA256 `fd843160c4139852ed448f41c260a1b825532091bf99b900e424fe3ec438ef27` ([receipt](mips32/corelib.json)), verified 184-file builtin-PAL pack. Five unchanged CLI-exported managed programs each passed twice in the FPU-enabled full guest: [RuntimePlatform](mips32/RuntimePlatform.json), [BclAbi](mips32/BclAbi.json) (32-bit pointer/C long/NFloat, big endian), [Portability](mips32/Portability.json) ([STW](mips32/GC-stop-the-world.err), [incremental](mips32/GC-incremental.err), six Unity GC collections each), [LinuxFileTime64](mips32/LinuxFileTime64.json) (including post-2038 timestamp), [UnixLibrary](mips32/UnixLibrary.json). [Serial record](mips32/serial.log), [guest receipt](mips32/guest-receipt.json). No new runtime changes beyond the earlier MIPS collector musl fixes. **75/75** core configurations across fifteen actual musl targets.


## Phase 2: RISC-V32 (little-endian ILP32D)

Bootlin `riscv32-ilp32d--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, checksum-verified archive SHA256 `f15e9ed67724b249eb149126eb6ed945648c3cdcd3c1c484b23c1a12df368391`. ELF32 little-endian double-float ABI, `/lib/ld-musl-riscv32.so.1`. The independent [atomic control](riscv32/atomic.out) passed in QEMU user and the main-thread stack probe required a full guest as for other 32-bit targets. Both [stack and atomic controls](riscv32/stack-and-atomic-guest.log) passed in the independent full kernel. Locked source CoreLib SHA256 `e3b2e3e7799e593b94b9498b0baa8bae8d66ac4ddedf9cf7afa9887aaeb85c32`, [receipt](riscv32/corelib.json), 184-file builtin-PAL pack.

The first real Linux 6.6.93 guest ran four of five immutable managed cases but [LinuxFileTime64 failed its length assertion](riscv32/linux-6.6.93-managed-failure.log) because `pwrite` discarded the high 32 bits of its offset. This was independently reproduced with an [ordinary C program](riscv32/pwrite64.c) using the exact same musl libc, which returned file length 18 instead of 4294967314 [on that kernel](riscv32/pwrite64-linux-6.6.93.log), despite `lseek` correctly accepting the large offset. Linux upstream [commit a9ad73295cc1](https://kernel.googlesource.com/pub/scm/linux/kernel/git/kpsingh/linux/+/a9ad73295cc1e3af0253eee7d08943b2419444c4) identifies the RV32 syscall-wrapper register-passing defect. The tested 6.6.93 source did not contain the corrected wrapper.

The **unmodified official Linux 6.12.60 kernel** was built instead from `https://cdn.kernel.org/pub/linux/kernel/v6.x/linux-6.12.60.tar.xz` SHA256 `a63096b2147411d683cecbf87622bb2ff4885bac2b3641d3d4f10250c89cdcf8`, which contains upstream's fixed wrapper. Exact [kernel configuration](riscv32/kernel.config), SHA256 `8aca27e6fa96377e220583b1be830abcefbcfaafbd83c07e79dd2f8f31dc06a1`, built with `make ARCH=riscv CROSS_COMPILE=<Bootlin-prefix> -j6 Image`; Image SHA256 `83c68eafc8f760a3b20a76b84e4b730dd28fb09381a5205c5efd9c3c4648b268`. The same C executable now [returns the correct 4294967314-byte length](riscv32/pwrite64-linux-6.12.60.log). No WindAOT file API workaround, changed managed assertion or regenerated managed executable was involved. Older kernels missing this upstream RV32 syscall fix cannot be claimed compatible.

QEMU 10.0.13 from verified Debian package SHA256 `80effad6aa07c09a7532e1b731c04ec9a32c545c2b9597320ec16ae59d2f34a2`, Debian OpenSBI 1.6 package SHA256 `dc4a43bd21a0ca11771ed8b19ee6fa8476d1d0f4976bd0b27c0357c699d27e1e`, actual RV32 virt guest with no NIC. Same musl toolchain, static BusyBox 1.37.0 (source SHA256 `3311dff32e746499f4df0d5df04d7eb396382d7e108bb9250e7b519b837043a4`, exact [config](riscv32/busybox.config)), dynamic managed images and full DSO closure are genuine musl.

Five unchanged CLI-exported managed programs each passed twice in the fixed-kernel guest: [RuntimePlatform](riscv32/RuntimePlatform.json), [BclAbi](riscv32/BclAbi.json) (32-bit pointer/C long/NFloat, little endian), [Portability](riscv32/Portability.json) ([STW](riscv32/GC-stop-the-world.err), [incremental](riscv32/GC-incremental.err), six actual Unity GC collections each), [LinuxFileTime64](riscv32/LinuxFileTime64.json) (large file plus post-2038 timestamp), [UnixLibrary](riscv32/UnixLibrary.json). [Serial record](riscv32/serial.log), [guest receipt](riscv32/guest-receipt.json). No runtime modification beyond admitting the target profile, BCL and ELF/toolchain contracts. **80/80** core configurations across sixteen actual musl targets.


## Phase 2: PPC32 (big-endian ILP32, 750)

Bootlin `powerpc-e300c3--musl--stable-2025.08-1`, GCC 14.3.0/musl 1.2.5, verified archive SHA256 `5f628b374b6857f4b4ceabe5e41b2565b07985a7e444978c87b0f864bb5a47fc`. The toolchain was built with `--with-cpu-32=e300c3` ([compiler configuration](ppc32/gcc-config.txt)), non-SPE conventional hard-float, not an e500/440FP sysroot. The independent C++11 worker/atomic control was compiled with `-mcpu=750` and linked the complete real musl dependency set (libatomic, libstdc++, libgcc_s and libc, [readelf](ppc32/elf.txt)); it passed under both QEMU [750](ppc32/thread-atomic-750.out) and [e300c3](ppc32/thread-atomic-e300c3.out). The main-thread stack probe required a full Linux kernel guest, as for other 32-bit musl targets.

Built the unchanged official Linux 6.6.93 source archive (SHA256 `0d79ff359635e9f009f1e330deed5f3aefd8c452b80660bffdc504b877797719`) with the verified Bootlin compiler using `make ARCH=powerpc CROSS_COMPILE=<Bootlin-prefix> -j6 vmlinux`. Exact [kernel configuration](ppc32/kernel.config) enables PPC32 Book3S, PowerMac, FPU, Open Firmware trampoline, script loading, serial ESCC ttyS0, CUDA/PMU power control, initramfs and required ordinary Linux APIs; SHA256 `0d9e84a951ea2d90e4df143845d23c44356c3c5032a3f7bb0396ff22e9a8e51b`; kernel ELF SHA256 `50f1b16164abd4951dbdddb0d3cdab050ff33c0a41b2cba397d9163ff60d7a77`. Guest QEMU 10.0.13 from signed Debian package SHA256 `c4802b8dcf26d35a74d9206520a6779890e2d92e229c0ebe1348b26c324dbfd2`, machine mac99 with **CPU 750**, single CPU and single TCG thread; no NIC. The QEMU ROM directory includes `vgabios-stdvga.bin` from the verified Debian SeaBIOS package. Static BusyBox 1.37.0 (same checksum-pinned source `3311dff32e746499f4df0d5df04d7eb396382d7e108bb9250e7b519b837043a4`, [config](ppc32/busybox.config)) provides only the control shell. All managed process dependencies use genuine musl. Both actual [native stack and atomic controls](ppc32/stack-and-atomic-guest.log) passed within that Linux kernel and it powered off normally.

Source-built and verified CoreLib `eff1a83e57e0da327e43284bf29cc8509f6165780eb5f244e638766382400ebd`, [receipt](ppc32/corelib.json), 184-file builtin-PAL pack. The original [glibc pack is rejected](ppc32/wrong-pack.log). Invariant builtin PAL subset. All five freshly CLI-exported managed apps were compiled with `-mcpu=750`, verified exact target ABI, ELF32 big-endian, `/lib/ld-musl-powerpc.so.1`, and complete dynamic closure, then actually executed on the same 750 guest twice: [RuntimePlatform](ppc32/RuntimePlatform.json), [BclAbi](ppc32/BclAbi.json) (32-bit pointer/C long/NFloat, big-endian), [Portability](ppc32/Portability.json) ([STW](ppc32/GC-stop-the-world.err), [incremental](ppc32/GC-incremental.err), six actual Unity GC collections each), [LinuxFileTime64](ppc32/LinuxFileTime64.json) (large files, post-2038 timestamp), [UnixLibrary](ppc32/UnixLibrary.json). [Serial record](ppc32/serial.log), [guest receipt](ppc32/guest-receipt.json). No additional runtime or collector special case needed; no claim about every PPC CPU variant or full 750 physical hardware verification. **85/85** core configurations across seventeen actual musl targets.


## Phase 2: SH4 (little-endian ILP32, conventional double FPU)

Bootlin `sh-sh4--musl--stable-2025.08-1`, GCC 14.3.0 / musl 1.2.5, verified archive SHA256 `cd08c2335b4676c3f51a8dd3b1b43cb02a8148b5c118b9c439f481ddb51bacf6`. Compiler predefined `__sh__`, `__SH4__` and `__SH_FPU_DOUBLE__`. Earlier [two-worker atomic probe](sh4-preflight/thread-atomic.out) passed in QEMU user mode; main-thread stack queries required a genuine Linux guest.

The checksum-verified unmodified official Linux 6.6.93 archive (SHA256 `0d79ff359635e9f009f1e330deed5f3aefd8c452b80660bffdc504b877797719`) produced [the exact SH7751R R2D+ kernel configuration](sh4/kernel.config), SHA256 `a8e9aae495ed58640c809b6639292254d3aa2c5fe1820288e409cad1184532d1`, `make ARCH=sh CROSS_COMPILE=<Bootlin-prefix> -j6 zImage`; zImage SHA256 `6fc5bab6e17781a54cdd4ed15e4986dbba71f6c621d5cbc898ea9e0fb4c4189f`. R2D+ is a fixed 64 MiB board, QEMU 10.0.13 signed Debian package SHA256 `90fb5b804219f1716b94266a805efcfff41d090d640fd5d8ac0d64480cb67a21`, machine r2d, CPU sh7751r, single CPU and TCG thread, serial ttySC1, no NIC. Static BusyBox 1.37.0 (source SHA256 `3311dff32e746499f4df0d5df04d7eb396382d7e108bb9250e7b519b837043a4`, exact [configuration](sh4/busybox.config)) provides only control shell. The actual [native main-thread stack and atomic controls](sh4/stack-and-atomic-guest.log) passed and the guest powered off normally.

Source-built target CoreLib SHA256 `fe52b9dc1dfec5b6e3762bde427cd805b51cf1ef6046622d69ef2916ce03acc7`, [receipt](sh4/corelib.json), verified 184-file builtin-PAL pack. Wrong [glibc pack rejected](sh4/wrong-pack.log). ELF32 little endian SH4, real `/lib/ld-musl-sh.so.1` and complete dynamic dependency closure. The only GLIBC_2.2 compiler-runtime version requirement is the historical libgcc_s weak frame registration noted in Phase 1; the narrow provider-sensitive exception is now admitted for SH4 exactly as for s390x. No dynamic glibc or compatibility layer exists in the guest.

All five unchanged CLI-exported managed apps ran twice in that 64 MiB Linux guest: [RuntimePlatform](sh4/RuntimePlatform.json), [BclAbi](sh4/BclAbi.json) (32-bit pointer/C long/NFloat, little endian), [Portability](sh4/Portability.json) ([STW](sh4/GC-stop-the-world.err) and [incremental](sh4/GC-incremental.err), six actual Unity GC collections per mode), [LinuxFileTime64](sh4/LinuxFileTime64.json) (including >4 GiB and timestamp in 2042), [UnixLibrary](sh4/UnixLibrary.json). [Serial record](sh4/serial.log), [guest receipt](sh4/guest-receipt.json). No new runtime or collector code was required, only target/BCL admission and the compiler-runtime version label check. Musl SH4 remains an experimental port, and only this little-endian FPU configuration has been tested, not physical hardware or every application. **90/90** core configurations across eighteen actual musl architectures.
