# Linux x64 glibc 2.14 feasibility

Status: **target compatibility not yet demonstrated for WindAOT**. This is a diagnostic branch; main and original application sources unchanged.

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
