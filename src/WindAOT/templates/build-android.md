Build one Android shared library with Android @ANDROID_TOOLCHAIN@. Set
ANDROID_NDK_HOME to the NDK directory. Use a separate build directory for
each ABI. For example, in a POSIX shell with CMake and Ninja installed, run

    cmake -S . -B build-@ABI@ -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" -DANDROID_ABI=@ABI@ -DANDROID_PLATFORM=android-@MIN_OS@
    cmake --build build-@ABI@ --target app --parallel 2

Release defaults to `-DWINDAOT_SYMBOLS=strip`. At configure time use
`-DWINDAOT_SYMBOLS=keep` for embedded debug information or
`-DWINDAOT_SYMBOLS=separate` to archive
`build-@ABI@/symbols/libwindaot_app.so.dbg` alongside a stripped library.
`-DCMAKE_BUILD_TYPE=Debug` always keeps full native debug information.
When packaging with AGP, set
`packaging.jniLibs.keepDebugSymbols.add('**/libwindaot_app.so')` in the
application's `android` block to preserve the CMake output.

The native output is libwindaot_app.so. Keep the application minSdk equal to
@MIN_OS@. The Android Studio project export includes a Java activity and stages
the runfiles. A standalone library needs a host and its application assets.
Package the matching pal/libSystem.Globalization.Native.so if present.
When pal/libSystem.Security.Cryptography.Native.Android.so is present, include
it and the matching JAR in the application. From Java, call
`System.loadLibrary("System.Security.Cryptography.Native.Android")` before
loading the application library so the cryptography JNI entry points are ready.

AndroidHost.h declares two alternative entries. Choose one worker per
process and keep the library loaded. A native host can call windaot_main
with UTF-8 arguments, including a program name and argv[argc] == NULL.
It supplies the working directory and handles output itself.

A Java host can register windaot_android_run on its own class with
RegisterNatives. Use a static native int method with JNI descriptor
(Ljava/lang/String;[Ljava/lang/String;)I and define static void
onOutput(String) on that same class. Preserve these names when shrinking.
Pass an absolute app files directory and the arguments after the program
name. The bridge changes the process working directory for the call.
Callbacks can arrive on other threads. Dispatch UI work in the app.
The host owns JNI_OnLoad, lifecycle events and any rendering.
