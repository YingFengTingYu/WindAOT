# Linux musl (experimental)

Linux libc is a target dimension, not a host preference. Existing `--platform linux` exports use glibc. Choose `--linux-libc musl` (MSBuild: `WindAOTLinuxLibc=musl`) and a CPU for a separate `linux-musl-*` runtime pack. The portable Linux BCL layer is shared only after auditing the signed Microsoft packages' IL, metadata (ignoring MVID), resources and FieldRVA data. The native PAL and CoreLib remain target-specific. `--min-os` describes glibc's symbol-version baseline and cannot be used for musl; the ELF must use the musl dynamic loader and not depend on GLIBC versions. This stage does not claim support for static linking or an arbitrary minimum musl version.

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
