# Capture an Android application project

Use Python 3.11+ and the [.NET 11 Android toolchain](README.md). Start with
a trusted isolated copy of the application, referenced projects and shared
build files, with fresh bin and obj directories. The command works directly
in the supplied copy. MSBuild executes the project's build logic and writes
its normal intermediate outputs there. Keep the capture and Gradle outputs
outside the copy and use new, separate directory names on each run.

Use the `tools/AndroidSdk` directory in the extracted kit or
`evaluation/AndroidSdk` in a checkout. With the SDK, NDK and JDK configured, run

~~~text
python -B capture_project.py --project-copy /work/copy/App.csproj --rid android-x64 -p AndroidSdkBuildToolsVersion=37.0.0 -p AndroidSdkBuildToolsVersionForCompile=37.0.0 /work/live
~~~

* Choose one RID per invocation. The 37.2.31 NativeAOT workload offers
  android-x64, android-arm64 and android-arm. The wrapper derives the ABI.
* Supply explicit paths with `--sdk`, `--ndk` and `--jdk`. For multi-target
  projects select the Android TFM with `--framework net11.0-android`. For
  custom intermediate layouts use `--obj` to locate the actual RID directory.
* Add `-p RestoreSources=/work/feed` for a local feed or pass an absolute
  RestoreConfigFile path. See `--help` for accepted properties. MSBuild
  resolves relative property paths from the project. `--no-restore` skips
  application restore when the same configuration has already been restored.
  The metadata inspector still uses the .NET SDK to run its own C# file.
* For one-step Gradle export append
  `--windaot /tools/windaot --android-project /work/gradle`.
  For analysis only append `--windaot /tools/windaot --check`.
  Both accept a managed DLL or a native executable path. The installed locked
  bundle can use a source-built CoreLib for the exact captured RID and product
  patch, with its matching Android PAL. The SDK's own JNI bindings, generated
  type maps and bootstrap tables stay bound to the capture. External v1 packs
  have no SDK bootstrap contract. For a stock comparison, pass
  `--runtime-pack /path/to/microsoft.netcore.app.runtime.android-x64/11.0.1`
  or select the corresponding locked official bundle. The target must match
  the captured RID and framework version.

The wrapper runs Release restore, the response-only WindAOTCaptureAndroid
target and the existing capture.py validator in order. It stops on the first
failed stage. A successful capture remains available if WindAOT then fails.
It performs no APK build, installation or device operation. Check the
[capture contract](README.md) for SDK assumptions and test coverage.
