# Android shared library probe

This standalone debug app exercises a C ABI from two Android entry points. A Java
Activity calls a static JNI method. Android's NativeActivity loads the same
`libhost.so` in a separate `:native` process and calls `ANativeActivity_onCreate`.
Both use the [same loader](app/src/main/cpp/host.cpp). Neither stores an Activity
reference or a `JNIEnv*`. All callbacks run on the Android main thread.

## Library contract

Build [Game](Game/Game.csproj) with `dotnet build Game -c Release` from this
directory. The input is a plain .NET 11 library without Main. Keep
`Game.runtimeconfig.json` beside `Game.dll` for invariant globalization.
Supply an Android AAR containing `jni/<abi>/libgame.so` and its native dependencies
for each selected ABI. The host discovers the ABIs from the AAR.

* The WindAOT adapter expects `int32_t windaot_runtime_init(void)`. Zero means
  success. The probe calls it twice in each process to test idempotence. The
  module initializer must run once. A missing symbol or startup failure prevents
  dispatch. The loader retains its reference until process exit.
* For an official NativeAOT library built separately with the same game ABI,
  pass `-PnativeAot=true` to skip the WindAOT initialization step. The host
  never infers the provider from a missing symbol.
* `int32_t game_event(int32_t kind)` receives create (1), resume (2), pause (3)
  and destroy (4). It returns a per-process sequence number. Resume requests a
  GC before reading the managed state. Negative results indicate an invalid
  event (-1), missing state or incorrect initialization count (-2), or a caught
  managed exception (-3).

## Check the compiler boundary

Run `python check.py <windaot> <sdk> <refs>` with the path to the compiler
(executable or managed DLL), a .NET 11 SDK directory and the corresponding
`Microsoft.NETCore.App.Ref/<version>/ref/net11.0` directory. The test uses
the x86_64 Android implementation pack. It checks a valid signature, conflicts
with app-only options, missing, duplicate and reserved names, and an invalid
native signature. No Android device is needed.

## Build and run

Use JDK 21, Gradle 9.3.1, Android SDK 36, NDK r27d, CMake and Ninja. From
this directory in PowerShell, use a WindAOT build with `--android-library`
and an installed .NET 11 Android implementation pack for the selected ABI.
Choose a fresh export folder. To build for multiple ABIs, supply a comma-separated
list to `--abi`. The consumer builds its JNI host only for ABIs in the AAR.
The optional packaging check uses Python 3 and the NDK's `llvm-nm` on PATH.
It expects the invariant WindAOT build and the same ABI list as the export.

```powershell
$export = Join-Path $env:TEMP "game-$([guid]::NewGuid())"
$env:CMAKE_BUILD_PARALLEL_LEVEL = '1'
windaot Game/bin/Release/net11.0/Game.dll --platform android --android-library game --android-project $export --abi x86_64 --min-os 24
if ($LASTEXITCODE) { throw 'Library export failed' }
gradle -p $export --max-workers=1 :library:assembleDebug
if ($LASTEXITCODE) { throw 'AAR build failed' }
$aar = Join-Path $export 'library/build/outputs/aar/library-debug.aar'
gradle --max-workers=1 "-PwindAar=$aar" :app:assembleDebug
if ($LASTEXITCODE) { throw 'Host build failed' }
python verify.py $aar app/build/outputs/apk/debug/app-debug.apk x86_64
if ($LASTEXITCODE) { throw 'Package check failed' }
adb install -r app/build/outputs/apk/debug/app-debug.apk
adb shell am start -W -n org.windaot.libraryhost/.MainActivity
adb shell input keyevent BACK
adb shell am start -W -n org.windaot.libraryhost/android.app.NativeActivity
adb shell input keyevent BACK
adb logcat -d -s LibraryHost:I
```

Both activities are empty and launch explicitly. On a fresh process, look for
`java create seq=1`, `java resume seq=2`, `java pause seq=3` and
`java destroy seq=4`. Expect the same sequence with `native` in another PID.
Check for `FAIL` or Android exceptions. Reopening an activity in a surviving
process continues the sequence. Process termination can skip destroy, so use
Back for the lifecycle check. Compiling the host alone does not exercise the
library or confirm Android runtime behavior.
