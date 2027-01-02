# Linux x64 optional glibc 2.14+ baseline

Select `--min-os 2.14` / `WINDAOT_MIN_OS=2.14` with a matching target
sysroot, CRT, headers and C++ libraries. The existing minimum-version
check audits the resulting ELF. It cannot lower the requirements of
host libraries. This evaluation leaves the default toolchain unchanged.

The [completed rebuild](Zero-runtime-source-2.14.1.md#completed-zero-source-change-rebuild)
used unmodified runtime sources for Runtime112629. Its highest direct
glibc import was 2.14 and it returned 100 with the native 2.14.1 loader.
The [frozen core probes](Core-2.14.1-native-retest.json) matched 10/10
oracles using previously built binaries. The [TLS retests](TLS-2.14-2.17-retest.json)
record 24/24 on native 2.14.1. Only Runtime112629 received the complete
source rebuild with the 2.14.1 toolchain. Exact 2.14.0 and older kernels
were not tested.

## Historical diagnostics

glibc 2.12 is unsupported. The [2.12 investigation](FINAL.md) and the
following experiments record intermediate results, including failures.
The diagnostic patch named in those records remains on the research
branch at `e7cefc2dd00b73603b0422a8e72f7f9a078d6475`. It is excluded
from this integration. No runtime or deployment files changed.

The two scripts below reproduce parts of the 2.12 investigation. Neither
is used by the 2.14 build. They resolve paths relative to the script
directory and expect the original research workspace outside the checkout.

- [old-compiler-diagnostic.sh](old-compiler-diagnostic.sh) expects
  `x86_64-conda-linux-gnu/sysroot/` and `cxx-kit/` beside the script.
  The wrapper selects C++ when the invoked filename ends in `cxx`.
- [run-fixed-diagnostic.py](run-fixed-diagnostic.py) also expects
  `probes/<case>/`, `probes/<case>-build/`, the original IL under
  `../recovered/frozen/<case>/input/` and its reference output and result
  under `../regression/x64-retry/<case>/`. The optional `qemu` argument
  selects `../recovered/toolchains/qemu/usr/bin/qemu-x86_64`. The JSON
  receipts here record the results. Replaying them requires those inputs.

## Actual ELF audit
Four unchanged x64 matrix tests built with f002ff30072c489cecad6f9305c4bf7b8669a321 (Portability, BclAbi, RuntimePlatform, LinuxFileTime64) and one official NativeAOT test built using WindAOT 9888b37b36c0ec2997498572cb8a989dd0e53c1b (Runtime112629) require GLIBC_2.38, GLIBCXX_3.4.30, CXXABI_1.3.13. See elf-audit.json for SHA-256, exact imports and dependencies. Each ELF requires 21–22 distinct imported glibc symbols above 2.14. The host libstdc++.so.6 independently requires GLIBC_2.38 (23 imports >2.14), and libgcc_s.so.1 GLIBC_2.35 (5 imports >2.14).

| Version | Example symbols and origin |
|---|---|
| 2.38 | __isoc23_strtol/strtoul: host headers redirect old parsing APIs; runtime GC and BDWGC objects actually reference these; HTTP2 object also references __isoc23_strtoll. |
| 2.34 | __libc_start_main from target CRT; pthread, semaphore and dynamic-loader functions selected by new libc symbol defaults; most existed in separate old DSOs. |
| 2.33 | stat/fstat/lstat/fstat64 from host headers, file PAL and curl objects; older libc uses versioned stat wrappers. |
| 2.32 | pthread_getattr_np, pthread_sigmask, __libc_single_threaded; first two are newer default symbol versions, the last can be introduced by modern C++ headers. |
| 2.25 | getentropy in dn2cpp_system_native.cpp; already has a source fallback for glibc <2.25, so compile using the actual old target headers. |
| 2.17 | clock_gettime: formerly librt, current libc; used by runtime, .NET PAL, GC, curl, MbedTLS and nghttp2. |

Modern std::condition_variable/std::timed_mutex headers themselves assume pthread_cond_clockwait/pthread_mutex_clocklock. Actual GCC 14.2 compile of the C++11 probe against the old sysroot and its matching Linux 2.6.32 kernel headers failed at these undeclared functions, before linking. This is a configured C++ standard-library compatibility issue, not a C++11 syntax error.

## Real old-loader native positive control
Downloaded historical conda-forge CentOS 6 sysroot_linux-64 2.12-he073ed8_14 from the normal package channel, metadata MD5 verified (78c8c32c25226732442d101d4fe1d785), locally computed archive SHA256 1986dffad2c5dec97bd4671cfb78066e2698d3537932a8ec1d5d5e90858fd550. Matched kernel headers_linux-64 2.6.32-he073ed8_14 with metadata MD5 40c41dffc04c17136f02498538db1d2b. Extract lib64, usr/lib64, usr/include; no full container. The loader explicitly reports GNU C Library stable release version 2.12. Host: Debian 13, GCC 14.2, Linux kernel 6.18.64.

A real host-GCC compiled C smoke (baseline.c) linked explicitly against old CRT, headers, libc, libpthread, librt, libdl:
```sh
s=/absolute/path/to/extracted/sysroot
gcc --sysroot="$s" -std=gnu11 -fno-pie -c baseline.c -o baseline.o
gcc --sysroot="$s" -no-pie -nostdlib -Wl,--dynamic-linker=/lib64/ld-linux-x86-64.so.2 -Wl,--disable-new-dtags "$s/usr/lib64/crt1.o" "$s/usr/lib64/crti.o" baseline.o -L"$s/usr/lib64" -L"$s/lib64" -lc -lpthread -lrt -ldl "$s/usr/lib64/crtn.o" -o baseline
readelf -W --version-info baseline
"$s/lib64/ld-linux-x86-64.so.2" --library-path "$s/lib64" "$PWD/baseline"
```
Actual output: PASS: pthread semaphore monotonic clock fstat urandom dlopen strtol. All four DT_NEEDED DSOs have only GLIBC_2.2.5 requirements in the executable. This is a stronger *symbol floor* positive control than 2.14, but only tests libc 2.12 under a modern kernel, not old kernel behavior or complete WindAOT. A direct attempt to run the unchanged WindAOT RuntimePlatform with the same old loader errors before main, including GLIBC_2.38 absent and transitive libstdc++/libgcc requirements. This rules out simply using a version setting.

## Next engineering steps
1. Provide a reproducible glibc<=2.14 sysroot **and matching target-built C++ library / GCC unwind support**, old CRT and proper toolchain library search paths. Do not override modern libstdc++ ABI macros or hand-patch ELF versions to claim support. Avoid host fallback for headers/libraries.
2. Rebuild all target support from source: generated C++ and GC/runtime/PAL, compression, curl/nghttp2, Mbed TLS. Archived .NET PAL objects have their own undefined imports (old stat wrappers, accept4/epoll_create1, pthread robust APIs, and dynamic OpenSSL pointers), so inspect/rebuild for the target ABI rather than reuse arbitrary modern archives. Check direct+recursive ELF version requirements and any dlopen libraries (including system ICU/OpenSSL and client plugins). Bundled MbedTLS and invariant globalization can reduce optional dependencies but must preserve cryptographic guarantees and actual managed API behavior. Linux older kernels may lack facilities independently of glibc; check fallback and minimum kernel separately, including entropy, fd operations, timeout clocks, threading/GC and file-time semantics.
3. Existing exported Deployment.cmake/CheckElf.cmake accept glibc version ceiling and reject above-limit version requirements; they check the direct executable, not a full dynamic dependency closure. Preserve this hard failure and extend recursive audit/packaging; prohibit unsupported relocation modes such as DT_RELR on old loader.
4. Use original frozen x64 RuntimePlatform/Portability/BclAbi/LinuxFileTime64 outputs as differential oracles, plus actual networking and crypto tests with their selected target backend; verify on real old loader and preferably a matching historical kernel VM. Then investigate other architectures individually. glibc 2.14 predates glibc AArch64/PPC64LE/RISC-V/LoongArch support; cannot set a universal historical floor for architectures introduced later.

Primary references: [PyPA manylinux2010](https://github.com/pypa/manylinux/blob/main/README.rst) (historical GCC 8 + CentOS 6 glibc 2.12); [official .NET Linux build methodology](https://github.com/dotnet/runtime/blob/main/docs/project/linux-build-methodology.md) (target sysroot); [conda-forge sysroot recipes](https://github.com/conda-forge/linux-sysroot-feedstock). These historical environments are end-of-life; compatibility target is not a recommendation to use an obsolete OS for secure production services.

## C++11 old-loader positive control (second stage)
Historical conda-forge GCC 11.2 target C++ headers and shared libraries: `libstdcxx-ng-11.2.0-he4da1e4_8.tar.bz2` MD5 `cee237cb6cd08c65c2f74ada9524b768`, `libgcc-ng-11.2.0-h1d223b6_8.tar.bz2` MD5 `2de68a054a079032d30dcd54ebf2ecb9`, `libstdcxx-devel_linux-64-11.2.0-h0952999_8.tar.bz2` MD5 `e841cdfcb149bebde89d96c30c6ce201` (all verified). The actual target libstdc++ requires at most GLIBC_2.6; libgcc_s at most GLIBC_2.2.5. These are 15 MiB compressed/50 MiB extracted. Actual C++11 `cxx-old.cpp` built using host GCC14.2 with `-nostdinc++`, explicit old target C++ headers and linking against the old target libs/CRT (GCC14 crtbegin/end used for this diagnostic only). The ELF requires GLIBC_2.3.2, GLIBCXX_3.4.22, CXXABI_1.3, and actually executes with the same glibc2.12 loader plus target C++ library paths: output `ok` (thread, mutex, condition_variable wait_for, chrono, string, C++ exception caught). It demonstrates that compatible target C++ libraries remove the earlier host header and transitive glibc obstacle. Production should use an integrated toolchain rather than this mixed-version diagnostic. No support claim for WindAOT itself yet.

## Real WindAOT native build attempt (third stage)
Using unchanged 9888b37 Runtime112629 generated application/runtime copy and explicit old sysroot/target C++ library, CMake configuration succeeded (478 tasks; curl selected vendored Mbed TLS with HTTP/HTTPS). Existing export used AUTO/SYSTEM managed crypto; user now accepts glibc 2.12 and prefers optional Portable/Mbed TLS rather than forcing system OpenSSL compatibility. This first attempt is a diagnostic of that exact export, not a final crypto compatibility test. Actual compile-command `-fsyntax-only` of nine important sources passed eight unchanged (GC, threading, child process, cross-process mutex, file write, POSIX platform abstraction, socket events, sockets). `dn2cpp_system_native.cpp`, SystemNative_GetBootTimeTicks, failed because old headers do not declare CLOCK_BOOTTIME. Linux's [public UAPI header](https://github.com/torvalds/linux/blob/master/include/uapi/linux/time.h#L54) defines that clock ID as 7. The isolated generated copy now uses that ID only when targeting Linux headers lacking the macro; on an older kernel unsupported clock still returns -1, no substitution of CLOCK_MONOTONIC. The exact source delta is kept in `clock-boottime-experiment.patch`. All nine source syntax tests then passed; a separate C control using old glibc2.12 loader and clock ID 7 successfully returned positive boot elapsed seconds on Linux 6.18.64. This is not a demonstration of an old kernel. Full build is in progress; no WindAOT execution claimed yet.

## First complete WindAOT test passed on real glibc 2.12 loader
Build completed: original official Runtime112629 program (9888b37, original assertions unchanged), 478 configured actions, with the documented clock-header delta applied only to the generated native runtime copy. Actual ELF 2,311,784 bytes, SHA-256 `92409e2ceaf5e371b1cdb3eb47d05e88e1492859e07925ebb8cc8c549590fb0a`; direct GLIBC_2.4 / GLIBCXX_3.4.29 / CXXABI_1.3.13. The actual loader dependency list resolves all eight required DSOs to the target CentOS6 sysroot and GCC11.2 target C++ support; maximum public glibc requirement in the transitive list is the standard C++ runtime's GLIBC_2.6. WindAOT's own CheckElf.cmake, explicitly invoked with 2.12, passed. Real old-loader execution returned **100**, the original official PASS exit code. Result and dependency file hashes are in `runtime112629-result.json`. This is evidence of a complete generated native application, not just a C/C++ control. It is one application, on modern Linux kernel 6.18.64 with the actual old userspace loader, not a guarantee of arbitrary managed functionality, old-kernel support, optional dynamically loaded libraries or other CPU ABIs. Next: fixed RuntimePlatform/Portability/BclAbi/LinuxFileTime64 probes and separate managed Portable/Mbed TLS tests.

## RuntimePlatform: native old-libc failure, QEMU and modern-libc controls pass
Re-exported original frozen RuntimePlatform with `--min-os 2.12 --crypto-backend portable --tls-provider mbedtls --invariant-globalization true`, using Unity GC and portable-wide just like previous matrix. Native source only clock-header diagnostic delta. Full native runtime and third-party sources built; GCC PCH exhausted cloud disk; disabled PCH through `CMAKE_DISABLE_PRECOMPILE_HEADERS=ON` (no program or ABI changes), then linked actual ELF with GLIBC_2.9 and passed requested 2.12 deployment ceiling. Direct old-loader native execution exits SIGSEGV twice, and both GC modes fail. The same exact ELF under modern host libc and same target C++ library returns 0, stdout byte-for-byte oracle. The same exact ELF under independent QEMU x86-64 user emulation and the **same** old user-space loader and libraries also returns 0 and matches the oracle. HWCAP mask changes did not resolve native failure. `LD_DEBUG=libs,versions` confirms DSOs initialize and main is entered. ptrace denied by sandbox; no bypass. See `RuntimePlatform-result.json` for evidence and hashes.

Independent diagnostic `legacy-time.c` built against exactly the same old sysroot demonstrates native `time()` and `sched_getcpu()` SIGSEGV, while `gettimeofday()` and `clock_gettime()` pass. With the same loader under QEMU all four pass. Native `/proc/self/maps` has vDSO but no vsyscall mapping; QEMU has `[vsyscall]`. Old target libc disassembly proves fixed calls: time calls `0xffffffffff600400`, sched_getcpu calls `0xffffffffff600800`. This establishes an environment-level old-libc compatibility restriction independent of WindAOT. RuntimePlatform does not directly import either symbol; its exact faulting path remains unverified. Do not change the host security configuration or call this native failure fixed; retain QEMU and native outcomes separately. Old-kernel support remains untested.

## Four frozen matrix applications (Portable crypto / MbedTLS / Invariant)
All were freshly exported using 9888b37 and the same locked x64 .NET 11.0.1 BCL input; `--min-os 2.12` and the unmodified target contract. RuntimePlatform built the matching Unity GC runtime with portable-wide and selected provider; the others reused the matching archive after byte-for-byte native source-tree comparison (including the same clock-header patch) and CMake target configuration validation. Disabled PCH after disk exhaustion, retaining native outputs. All four ELF deployment checks: **direct GLIBC_2.9 <= 2.12**. Two runs per application plus Portability STW and incremental. Native old-loader: 0/10 (SIGSEGV); independent QEMU with same old loader+libs and same frozen outputs: **10/10**. Portability GC mode evidence shows Unity GC 7.7.0, explicit STW and incremental each six collections; LinuxFileTime64 >4 GiB offsets/2042 timestamps match; BclAbi and RuntimePlatform match all original oracle bytes. Receipts in RuntimePlatform-result.json, RuntimePlatform-qemu-result.json, Portability-result.json, LinuxFileTime64-result.json and BclAbi-result.json. This does not erase native failures, and does not prove a complete historical OS/physical machine. `Runtime112629` was one separate native-positive official case with default provider configuration. The cloud kernel omits old vsyscall mappings, and no host security settings were changed.
