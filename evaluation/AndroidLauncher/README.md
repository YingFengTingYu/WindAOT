# Android shared library launcher

`launcher.cpp` runs a single trusted Android library in a fresh native process.
The library must export `extern "C" int windaot_main(int argc, char** argv)`.
Its first argument is the library path as passed to the launcher. Subsequent
arguments and the return code belong to the application. The process keeps the
library loaded through shutdown so callbacks and exit handlers can still run.

## Build a control pair

Use an NDK clang++ driver with an API 24 target. In this example `CXX` names the
compiler executable and `target` is one of `armv7a-linux-androideabi24`,
`aarch64-linux-android24`, `i686-linux-android24` or `x86_64-linux-android24`.
Build in a separate output directory per ABI.

```sh
src=/path/to/evaluation/AndroidLauncher
"$CXX" --target="$target" -std=c++11 -O2 -nostdlib++ -Wl,-z,max-page-size=16384 -fPIE -pie "$src/launcher.cpp" -ldl -o launcher
"$CXX" --target="$target" -std=c++11 -O2 -nostdlib++ -Wl,-z,max-page-size=16384 -fPIC -shared "$src/fixture.cpp" -o libfixture.so
```

The explicit segment alignment keeps r27d's 64-bit control files compatible
with the project ELF check. It does not change the device's runtime page size.
Run on an Android userspace of the same ABI. For Linux user-mode testing, use
the [Bionic runtime layout](../AndroidBionic/README.md) and an absolute path in
`runtime` pointing to the directory for this ABI. Choose `linker` for a 32-bit
target and `linker64` for a 64-bit target.

```sh
qemu-aarch64 -E LD_LIBRARY_PATH="$runtime" "$runtime/linker64" "$PWD/launcher" "$PWD/libfixture.so" "two words" "" "中文"
```

The control library prints the library path and three separate arguments, then
returns 37. Running with the library path alone returns 0. A missing library
argument returns 64, a failed load returns 127 and a missing export returns 126.
This tests the native entry point independently of JNI and APK startup.
