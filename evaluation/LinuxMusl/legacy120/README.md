# Experimental musl 1.2.0 compatibility

This is a compatibility experiment against the unchanged upstream musl 1.2.0 source, not a claim that the full WindAOT runtime passes yet. Modern musl targets and glibc remain unchanged. No minimum version is imposed on existing targets.

## Reproducible x64 C++11 control

- Upstream `musl-1.2.0.tar.gz`: SHA256 `c6de7b191139142d3f9a7b5b702c9cae1b5ee6e7f57e582da9328629408fd4e8`, matches Buildroot 2020.08 `package/musl/musl.hash` (its source signature was verified before recording the hash). Source URL: https://musl.libc.org/releases/musl-1.2.0.tar.gz.
- Bootlin `x86-64--musl--stable-2024.02-1`, gcc 12.3.0 archive SHA256 `f54778c2e50c4aa990c4b74545bb7018dec12324b89f879981430f5411fd27db`.
- Build pristine musl source with native GCC: `./configure --prefix=/usr --syslibdir=/lib && make -j4 && make DESTDIR=<staging> install`. Install those headers, libc and CRT files into a **disposable** extracted Bootlin sysroot. Replace both `/lib` and `/usr/lib` copies of libc and CRT (where present; `lib64` is a symlink to `lib`), ensure `/lib/ld-musl-x86_64.so.1` points to the exact older libc. Retain compiler's GCC C++ libraries and Linux UAPI headers. `libc.so` in both directories SHA256 `b6f43bba06a3c9fd4b8e644c5cf8b3227deb63969e88b0b96b8b10cef676658b`; old `crt1.o` SHA256 `2921f47957bb3e8a77728ccdec62ecd34a21d7c2cbe4f298a094c94f8748c78a`.
- Actual loader banner **Version 1.2.0**, actual link trace chooses sysroot `lib64/libc.so`, which is the same old file.
- Standalone threaded C++11 control compiled with `-std=c++11 -pthread`, actual interpreter `/lib/ld-musl-x86_64.so.1`, needed `libstdc++.so.6`, `libgcc_s.so.1`, `libc.so`. Native direct old loader with sysroot library path and QEMU user `-L <sysroot>` both returned exit 0, stdout `ok 1 8`. The test joins a worker incrementing a mutex-protected integer, throws/catches a C++ exception, checks the printed counter and `sizeof(time_t)`.

WindAOT five-case core matrix is pending; this control is not a managed app pass. i686 requires a real guest kernel if QEMU user main-thread stack queries time out.
