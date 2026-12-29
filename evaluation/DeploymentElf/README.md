# Deployment ELF checks

Run these commands from the repository root with CMake 3.20 or later. Use a fresh output
directory for each run. The tests link small fixtures and inspect them without executing
the generated binaries. The exported checker itself requires only CMake and, for a
glibc baseline or Android, GNU readelf or llvm-readelf.

## Linux

Use a glibc compiler that supports dynamic linking and a freestanding static link.

```sh
cmake -DOUT="$PWD/artifacts/elf-linux" -P evaluation/DeploymentElf/Check.cmake
```

Pass `-Dcc=/path/to/cc` and `-Dreader=/path/to/readelf` to select tools. Add
`-DCHECK_RELR=ON` on a toolchain that supports `-z pack-relative-relocs` and whose
ordinary test program requires at most glibc 2.36. The test verifies that a RELR
image fails the 2.35 check and passes at 2.36. [glibc 2.36 release notes](https://sourceware.org/pipermail/libc-alpha/2022-August/141193.html)

Without a requested glibc version the checker reads the linked ELF header only.
An explicit version requires a dynamic glibc executable and limits the version
requirements of that image. Check any separately deployed DSOs and the target
environment independently.

## Android

Use NDK r27d and Ninja. On Windows the NDK path can be supplied as
`"-DNDK=D:/path/to/android-ndk-r27d"`. Set `-Dninja=/path/to/ninja` if needed.

```sh
cmake -DOUT="$PWD/artifacts/elf-android" "-DNDK=$ANDROID_NDK_HOME" -P evaluation/DeploymentElf/Check.cmake
```

The tests cover all four supported Android ABIs and the NDK's android-25 alias for
android-24. A linked shared library can omit the program interpreter. Its Android
identity note records the CRT target API. The checker also inspects direct dependencies,
relocation tags and each loadable segment. The ABI, page size and API checks are
static. A passing ELF still needs packaging checks and a device test.

See the [Android linker changes](https://android.googlesource.com/platform/bionic/+/refs/heads/main/android-changes-for-ndk-developers.md)
and [Android page size guidance](https://developer.android.com/guide/practices/page-sizes).
