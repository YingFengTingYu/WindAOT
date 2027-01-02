## Linux Bionic (experimental)

This export is `linux-bionic-@CPU@`, an ordinary Linux command-line application
using Bionic, not an Android Activity or Gradle project. Select a Bionic toolchain
and matching BCL/PAL; glibc and musl libraries are not interchangeable.

For an Android NDK LLVM prebuilt directory (minimum API 28 for this example):

```sh
export WINDAOT_TARGET=@CPU@
export WINDAOT_BIONIC_LLVM=/absolute/path/to/ndk/toolchains/llvm/prebuilt/linux-x86_64
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE=LinuxBionicToolchain.cmake
cmake --build build
```

The helper defaults to the NDK Clang drivers, LLVM utilities, sysroot and LLD.
On a Windows host use the NDK's `windows-x86_64` directory. To select compatible
alternatives in a fresh build, pass `CMAKE_C_COMPILER`, `CMAKE_CXX_COMPILER`,
`CMAKE_ASM_COMPILER`, `CMAKE_SYSROOT` or individual tools such as
`CMAKE_READELF`. Select a linker through `LDFLAGS` (`-fuse-ld=` or
`--ld-path=`) or `CMAKE_LINKER_TYPE` on CMake 3.29+. The helper supplies
the target triple with `WINDAOT_BIONIC_API` (default 28, minimum 28).

Use the matching Bionic dynamic loader and runtime libraries on the execution
system. The NDK supplies link-time stubs, not a complete runnable Bionic rootfs.
The compiler and ELF checks reject another libc. `--min-os` is a glibc symbol
ceiling and does not apply. Native libraries, ICU and OpenSSL must be built for
Bionic; use portable cryptography and invariant globalization where appropriate.
The generated application has no dependency on an Android Java host.

For an AOSP LinuxBionic host SDK, set `WINDAOT_BIONIC_HOST_SDK` to its directory
containing the matching `crtbegin_dynamic.o`, `crtend_android.o`, `libc.so`,
`libm.so`, `libdl.so`, and the embedded-linker `embedded.ld` script. A pinned
x64 validation fixture is available from `evaluation/LinuxBionic/prepare_host_x64.py`
in the WindAOT source repository. The host SDK mode uses the AOSP embedded
linker and no PT_INTERP. Use the matching Bionic shared-library directory for
execution; do not add glibc libraries to that directory. The NDK mode instead
uses `/system/bin/linker64` (64-bit) or `/system/bin/linker` (32-bit).
ARM32 selects ARMv7 softfp, not Linux ARM hard-float. AOSP embedded host SDK
mode remains x64/ARM64 only.
