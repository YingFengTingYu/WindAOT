# musl 1.2.0 expanded architecture validation

**16/16 eligible WindAOT CPU targets, 80/80 original core regression configurations passed.** Every configuration was executed twice; the x64 baseline additionally ran directly on the native CPU with the old loader. This is a libc compatibility validation, not certification of all distributions or physical devices.

The four original targets are documented in [the baseline report](../README.md). The twelve new architectures are listed below; each result includes input and BCL hashes, ELF interpreter, dependency closure and execution receipts. The production source is frozen at `2a16da0a84e9b4ca6ed974929e761f8e180be19c` (same production source as `df10b23`), with the one capability fix `2c46dc375750fc673705b20b6cac225741d2e4ff` applied to the new GCC14/15 tests. RISC-V64 passed on the original baseline without that fix. The later performance merge `7ff3dfa` is **not** the production baseline for these receipts; run targeted integration regressions before merging this branch.

| Target | Cases | Execution | Receipt |
|---|---:|---|---|
| x64 | 5/5 | QEMU user + native CPU | [original](../results/x64/) |
| x86 | 5/5 | Linux system guest | [original](../results/x86/all-five-guest.json) |
| arm32 (ARMv7 hard-float) | 5/5 | Linux system guest | [original](../results/arm32/all-five-guest.json) |
| arm64 | 5/5 | QEMU user | [original](../results/arm64/) |
| riscv64 | 5/5 | QEMU user | [receipt](riscv64.json) |
| s390x | 5/5 | QEMU user | [receipt](s390x.json) |
| ppc64le | 5/5 | QEMU user | [receipt](ppc64le.json) |
| ppc64 (BE) | 5/5 | QEMU user | [receipt](ppc64.json) |
| mips64 (N64 BE) | 5/5 | QEMU user | [receipt](mips64.json) |
| mips64le (N64 LE) | 5/5 | QEMU user | [receipt](mips64le.json) |
| armv5 (soft-float) | 5/5 | ARMv7 Linux system guest executing v5TE binaries | [receipt](armv5.json) |
| armv6 (soft-float) | 5/5 | ARMv7 Linux system guest executing v6 binaries | [receipt](armv6.json) |
| mips32 (O32 BE hard-float) | 5/5 | Linux system guest | [receipt](mips32.json) |
| mips32le (O32 LE hard-float) | 5/5 | Linux system guest | [receipt](mips32le.json) |
| ppc32 (BE) | 5/5 | Linux system guest | [receipt](ppc32.json) |
| sh4 (LE) | 5/5 | Linux system guest | [receipt](sh4.json) |

All 16 passed the same five cases: RuntimePlatform, BclAbi, Portability, LinuxFileTime64, UnixLibrary. Portability additionally executed the Unity GC 7.7.0 stop-the-world and incremental modes (six collections each). File/time verifies a sparse file above 4 GiB and year-2042 timestamps; UnixLibrary verifies actual libc imports and explicit loading paths. No managed host or glibc compatibility shim was used.

## The single production compatibility fix

Upstream musl 1.2.0 lacks `qsort_r`. Zstd's dictionary builder selected a path referencing that undeclared symbol; GCC14 diagnosed the declaration error, while older toolchains could compile using a warning and not link the unused object. The CMake feature test now detects `qsort_r` for musl and selects existing upstream `ZSTD_USE_C90_QSORT=1` only when the target lacks it. Modern musl still selects its normal path. This is capability detection, not a compiler or libc version lock, and does not claim concurrent dictionary training was tested.

## Reproducing and interpreting the matrix

- Use the source archive and SHA256 in the [baseline report](../README.md), GCC12.3, GCC14.3 Bootlin or GCC15.2 cross-tools as recorded per target, plus the matching target pack from the same frozen source.
- Build musl 1.2.0 with the target cross compiler and ABI flags, stage **all** headers, libc, dynamic loader and CRT artifacts in a disposable sysroot; preserve compiler support libraries and Linux UAPI only. Compare the complete musl header inventory to the pristine staged installation (see [header verification](../pristine-headers.md)); individual architecture counts differ. Confirm the old loader banner, C++11 thread/exception/time/off_t smoke and dependency closure. The per-target evidence records archive checksums and ABI details.
- Run the immutable five cases with [the original evaluator](../../../check_linux_musl.py), `--repeat 2 --invariant-globalization --crypto-backend portable`, using the matching BCL pack and exact target sysroot. For 32-bit targets, use `--link-only` followed by [the system VM evaluator](../../../check_linux_musl_vm.py), verified static-shell guest root, target Linux kernel, QEMU system, original case directories and stack probe. QEMU-user stack discovery can differ from a full system; a link-only result must never be counted as execution.
- These results demonstrate the actual 1.2.0 deployment ABI with the tested toolchains, support-library closures and Linux kernels. They do not require builders to lock their compiler/linker versions or enforce a minimum via `--min-os`; newer toolchains must use matching libc/CRT/headers. They do not imply support for arbitrary older kernels, all .NET APIs, real hardware, non-invariant ICU or TLS handshakes. Existing experimental architecture labels remain unchanged.
- RV32 and LoongArch64 are excluded from 1.2.0 because upstream musl first supported them in 1.2.5. No old-version backport or fictitious execution result is claimed.

