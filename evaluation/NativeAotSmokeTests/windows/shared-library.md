# Windows x64 native DLLs without Main

**The original SharedLibrary driver returned 100** with SDK NativeAOT
11.0.1 and WindAOT. The same executable loaded each DLL by name. It
printed `Triggering GC` and `Throwing exception`. WindAOT returned 100
with the default GC setting, `DN2CPP_GC_INCREMENTAL=0` and
`DN2CPP_GC_INCREMENTAL=1`. The original CustomMainWithStubExe also
returned 100 under all three settings after the shared startup changes.

## Original inputs and reproduction

The [Windows interop commands](README.md#windows-interop-entry-points)
cover the DLL with its original driver and with explicit export selection.
To run just the DLL, pass `--project SharedLibrary` to
[windows_hosts.py](../windows_hosts.py).

Use the [locked archive and Windows setup](README.md). All four
[SharedLibrary files](https://github.com/dotnet/runtime/tree/ee358105ac01d75539f3b08a5afd8230664af4ff/src/tests/nativeaot/SmokeTests/SharedLibrary)
were compared byte for byte with the archive after the run.

1. Add the original CMake directory as a subdirectory of a CMake 3.16+
   project in an MSVC x64 developer shell. Set `CLR_CMAKE_TARGET_WIN32`
   and `CLR_CMAKE_HOST_WIN32` to ON, define `TARGET_WINDOWS`, and use
   `CMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded`. Build Release with Ninja.
   The original CMake project enables Control Flow Guard on the driver.
   Check the executable with `dumpbin /headers`.
2. Build the original csproj with the runner's standalone Release
   properties for net11.0. Use `-p:GenerateRuntimeConfigurationFiles=true`
   for the ordinary managed input. Keep its runtimeconfig next to the
   assembly. For the SDK control publish separately with
   `-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64`.
   The original project sets `NativeLib=Shared` and
   `StackTraceSupport=false`. The SDK response file contained
   `--nativelib` and both the feature and runtime knob for
   `System.Diagnostics.StackTrace.IsSupported` set to false.
3. Export the ordinary IL DLL with
   `--windows-library --platform windows --target x64 --runtime-pack $pack --reflection-discovery retained --reflection-members roots`.
   The CLI consumes IL and needs the DLL contract explicitly.
   `windaot.json` recorded `nativeLib=Shared` and
   `stackTraceSupport=false`. A separate `--check` found no compile
   gaps or dangling symbols. Build CMake target `app` in Release.
4. Copy `SharedLibraryDriver.exe` as `SharedLibrary.exe` beside each
   native DLL per the project's batch commands. Run each executable in a
   fresh process. The ordinary IL library has no CoreCLR process entry
   point. Compare both DLLs with `dumpbin /exports`.

| Local artifact | SHA-256 |
| --- | --- |
| Driver used for both runs | `cf8af56231a700e0f780063ffc591eec5c5432af45adf122fa16a2668b55ac75` |
| IL input | `c010b6b06f7d332883ae8e8c134f4ed79d2681a7ed025ee8577565f4d1b81f1c` |
| SDK DLL | `e89ee76e0b5c308ab278fc51651066e1e47e36a31224226ba1f6f81e40dbb947` |
| WindAOT DLL | `80908c91901a7be4d3691fae98b3275116a8bee33412f9d5d87bc73d386b8300` |

Both DLLs exposed all six original entry points. Neither exported
`main`, `wmain` or `__managed__Main`. The runtime-specific exports differ.
The driver joins a managed worker started from a module initializer via
`ReturnsPrimitiveInt`, checks bool and ASCII results, exercises Random,
allocation, GC, finalization, a filtered catch and a finally block, then
calls FreeLibrary. Its C++ char return check only observes the low byte.

## Lifetime and independent probe

The Microsoft [bootstrapper](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Bootstrap/main.cpp)
registers a runtime initialization callback for DLLs.
[NativeLibraryStartupMethod](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/Stubs/StartupCode/NativeLibraryStartupMethod.cs)
runs module initializers. [Runtime startup](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime/startup.cpp)
passes the DLL flag to the [Windows PAL](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Runtime/windows/PalMinWin.cpp)
to pin the module. WindAOT initializes once on the first managed
transition, outside DllMain, and pins the DLL for the process lifetime.
This also protects a custom shared host after its first transition.

Build [WindowsNativeLibrary](../../WindowsNativeLibrary) for the same SDK
and WindAOT configurations. Compile its driver with
`cl /utf-8 /EHsc /O2 /MT /guard:cf Driver.cpp /link /guard:cf` and run it
beside each DLL. Two native threads call the same export, verify a single
module initialization and modify separate UTF-16 buffers. The driver
releases the module handle, checks that the module remains loaded,
reopens it and verifies the retained counter. It checks signed and
unsigned 8-bit and 16-bit arguments, bool, and a non-ASCII char return.
Five fresh processes per configuration returned 100 for the SDK and
each WindAOT GC mode. The probe retained default stack trace support.

The current driver also checks thread statics and simultaneous first use
of shared objects on eight registered native threads. For the XP x64
configuration see the [downlevel run instructions](../../WindowsLegacy/README.md).

The CLI rejected the original library without the option, a managed
entry point in library mode, combining both host modes, x86, a
conflicting feature value and a content file shadowing the DLL.
`--check` rejected a library without named exports. The supported scope
here is desktop Windows x64. There is no hot-unload contract.
