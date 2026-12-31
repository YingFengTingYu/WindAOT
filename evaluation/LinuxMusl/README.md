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
