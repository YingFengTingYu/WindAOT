# Verified musl 1.2.0 compatibility

**20/20 original WindAOT core regression configurations passed** on four CPU targets, each against the precise upstream musl 1.2.0 headers, CRT, and dynamic loader. The runtime/compiler source is main commit `df10b23a4f6225fec061fc24ab6843185933589d`; no production runtime or compiler change was needed. The evaluation harness now accepts verified static-shell roots and offers optional x86 guest noapic boot to avoid a QEMU timer startup failure. Application assertions are unchanged.

| CPU | RuntimePlatform | BclAbi | Portability | LinuxFileTime64 | UnixLibrary | Execution |
| --- | --- | --- | --- | --- | --- | --- |
| x64 | Pass | Pass | Pass | Pass | Pass | 2 QEMU + 1 native CPU/target loader per case; [receipts](results/x64/) |
| x86 (i686) | Pass | Pass | Pass | Pass | Pass | 2 actual offline Linux 6.18.71 guest runs per case; [receipt](results/x86/all-five-guest.json) |
| ARM64 | Pass | Pass | Pass | Pass | Pass | 2 QEMU actual executable runs per case; [receipts](results/arm64/) |
| ARM32 (ARMv7 hard-float) | Pass | Pass | Pass | Pass | Pass | 2 actual offline Linux 6.18.71 guest runs per case; [receipt](results/arm32/all-five-guest.json) |

All four Portability cases additionally verified Unity GC 7.7.0 stop-the-world and incremental mode, six collections each. The unchanged LinuxFileTime64 case verifies a sparse file above 4 GiB and the year-2042 timestamp; UnixLibrary verifies libc P/Invoke and loader paths. No .NET host runtime or glibc compatibility layer participated in the generated programs. Every result records the actual ELF interpreter, full resolved library dependency closure and immutable assembly hashes. UnixLibrary uses frozen input SHA256 `8931e59b3797a4ed9ea8b4da2545cd81b35ad265e5911e95f9693510f1bab8d5` across all four.

This validates the **libc 1.2.0 deployment baseline with the pinned GCC 12.3 support-library closure and tested Linux kernel environments**; it does not certify old distributions, arbitrary independently built toolchains, all .NET APIs, TLS handshakes, or ancient kernels. Neither `--min-os` nor a mandatory newer libc restriction is introduced. Other musl targets retain their existing baselines and have not been rerun on 1.2.0 in this experiment; RV32 and LoongArch64 were added upstream in 1.2.5. Choose a matching toolchain and target pack. See [pristine header verification](pristine-headers.md), [i686 preflight](x86-preflight.md), and [ARM preflight](arm-preflight.md).

## Historical x64 toolchain preflight
### Reproducible x64 C++11 control

- Upstream `musl-1.2.0.tar.gz`: SHA256 `c6de7b191139142d3f9a7b5b702c9cae1b5ee6e7f57e582da9328629408fd4e8`, matches Buildroot 2020.08 `package/musl/musl.hash` (its source signature was verified before recording the hash). Source URL: https://musl.libc.org/releases/musl-1.2.0.tar.gz.
- Bootlin `x86-64--musl--stable-2024.02-1`, gcc 12.3.0 archive SHA256 `f54778c2e50c4aa990c4b74545bb7018dec12324b89f879981430f5411fd27db`.
- Build pristine musl source with native GCC: `./configure --prefix=/usr --syslibdir=/lib && make -j4 && make DESTDIR=<staging> install`. Install those headers, libc and CRT files into a **disposable** extracted Bootlin sysroot. Replace both `/lib` and `/usr/lib` copies of libc and CRT (where present; `lib64` is a symlink to `lib`), ensure `/lib/ld-musl-x86_64.so.1` points to the exact older libc. Retain compiler's GCC C++ libraries and Linux UAPI headers. `libc.so` in both directories SHA256 `b6f43bba06a3c9fd4b8e644c5cf8b3227deb63969e88b0b96b8b10cef676658b`; old `crt1.o` SHA256 `2921f47957bb3e8a77728ccdec62ecd34a21d7c2cbe4f298a094c94f8748c78a`.
- Actual loader banner **Version 1.2.0**, actual link trace chooses sysroot `lib64/libc.so`, which is the same old file.
- Standalone threaded C++11 control compiled with `-std=c++11 -pthread`, actual interpreter `/lib/ld-musl-x86_64.so.1`, needed `libstdc++.so.6`, `libgcc_s.so.1`, `libc.so`. Native direct old loader with sysroot library path and QEMU user `-L <sysroot>` both returned exit 0, stdout `ok 1 8`. The test joins a worker incrementing a mutex-protected integer, throws/catches a C++ exception, checks the printed counter and `sizeof(time_t)`.

This standalone control preceded the completed five-case WindAOT core matrix above; it is not itself a managed app pass. i686 requires a real guest kernel if QEMU user main-thread stack queries time out.
