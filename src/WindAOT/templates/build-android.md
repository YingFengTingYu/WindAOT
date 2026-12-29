Build one Android shared library with Android NDK r27 or later. Set
ANDROID_NDK_HOME to the NDK directory. Use a separate build directory for
each ABI. For example, in a POSIX shell with CMake and Ninja installed, run

    cmake -S . -B build-@ABI@ -G Ninja -DCMAKE_BUILD_TYPE=Release -DCMAKE_TOOLCHAIN_FILE="$ANDROID_NDK_HOME/build/cmake/android.toolchain.cmake" -DANDROID_ABI=@ABI@ -DANDROID_PLATFORM=android-@MIN_OS@
    cmake --build build-@ABI@ --target app --parallel 2

The native output is libwindaot_app.so. Keep the application minSdk equal to
@MIN_OS@. The Android Studio project export includes a Java activity and stages
the runfiles. A standalone library needs a host and its application assets.
