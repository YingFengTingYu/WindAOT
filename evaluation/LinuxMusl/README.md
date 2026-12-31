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
