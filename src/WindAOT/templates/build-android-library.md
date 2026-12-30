Build the shared library with Clang from Android @ANDROID_TOOLCHAIN@ and a matching API level.
Use a separate build directory for each ABI. In a POSIX shell run

    cmake -S . -B build-@ABI@ -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" -DANDROID_ABI=@ABI@ -DANDROID_PLATFORM=android-@MIN_OS@
    cmake --build build-@ABI@ --target app --parallel 2

Release defaults to `-DWINDAOT_SYMBOLS=strip`. At configure time use
`-DWINDAOT_SYMBOLS=keep` for embedded debug information or
`-DWINDAOT_SYMBOLS=separate` to archive
`build-@ABI@/symbols/lib@ANDROID_LIBRARY@.so.dbg` alongside a stripped library.
`-DCMAKE_BUILD_TYPE=Debug` always keeps full native debug information.
When packaging with AGP, set
`packaging.jniLibs.keepDebugSymbols.add('**/lib@ANDROID_LIBRARY@.so')` in the
application's `android` block to preserve the CMake output.

Package lib@ANDROID_LIBRARY@.so and the matching pal/libSystem.Globalization.Native.so
if present. The host provides the Activity, assets and any JNI registration.
The public symbols are listed in generated/windaot.exports. The host may call
`int32_t windaot_runtime_init(void)` before entering the exported managed methods.
Zero means ready. A negative value means startup failed or reentered. Repeated
calls after success do not rerun module initializers. Load once per process
and keep the library loaded until process exit. Catch managed exceptions in
your exported methods before they cross the native boundary.
