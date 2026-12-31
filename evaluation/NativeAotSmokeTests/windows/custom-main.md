# Windows x64 custom native entry points

**Both original projects returned 100.** The original native `wmain`
calls the managed export first, then returns the result of
`__managed__Main(argc, argv)`. Running the ordinary CoreCLR apphost
bypassed the native call and returned 39 for each project.

| Original project | Native companion | SDK NativeAOT 11.0.1 | WindAOT default / GC=0 / GC=1 |
| --- | --- | --- | --- |
| CustomMain | CustomMainNative.lib | 100 | 100 / 100 / 100 |
| CustomMainWithStubExe | CustomMainWithStubExeNative.exe | 100 | 100 / 100 / 100 |

## Reproduction

The [Windows interop commands](README.md#windows-interop-entry-points)
run both hosts. For just these cases pass `--project CustomMain --project CustomMainWithStubExe`
to [windows_hosts.py](../windows_hosts.py).

Use the SDK, locked runtime pack and SHA-256 pinned archive in the
[Windows instructions](README.md). Extract `CustomMain` and
`CustomMainWithStubExe` from `src/tests/nativeaot` at dotnet/runtime
`ee358105ac01d75539f3b08a5afd8230664af4ff`. Keep all four files in
each original project unchanged, including the CMake project and C++ host.
These projects are siblings of SmokeTests.

1. From an MSVC x64 developer shell, configure the original CMake projects
   as subdirectories of a CMake 3.16+ wrapper. Set `CLR_CMAKE_HOST_WIN32`
   to ON, add the `TARGET_WINDOWS` compile definition and use
   `CMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded` for Release. Matching the
   static CRT avoids mixing MSVCRT and LIBCMT in the executable.
2. Build each original csproj using the Windows runner's Release properties
   and net11.0, with `LibFileExt=.lib` and both
   `AppendTargetFrameworkToOutputPath` and
   `AppendRuntimeIdentifierToOutputPath` false. For the SDK NativeAOT
   controls use a separate output directory with a trailing slash in
   `OutputPath`. Place `CustomMainNative.lib` there before publishing
   CustomMain. Use `-p:PublishAot=true -p:RuntimeFrameworkVersion=11.0.1 -r win-x64`.
3. Export the ordinary Release DLLs with `--platform windows --target x64`,
   `--runtime-pack $pack --reflection-discovery retained --reflection-members roots`.
   Pass `--custom-native-main executable` for `CustomNativeMain=true` with
   an empty NativeLib. Pass `--custom-native-main shared` for
   `CustomNativeMain=true` with `NativeLib=Shared`. The CLI consumes
   assemblies, so supply this project policy explicitly.
4. Build generated CMake target `app` in Release with Ninja. For the
   executable pass the full path to the same static library in
   `-DWINDAOT_NATIVE_MAIN_LIBRARY:FILEPATH=...`. For each shared-library
   control copy the same original native stub next to the DLL under the name
   `CustomMainWithStubExe.exe` as specified in the upstream project.
   Run the native programs directly. For WindAOT repeat with
   `DN2CPP_GC_INCREMENTAL=0` and `1`.

The [SDK build targets](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/BuildIntegration/Microsoft.NETCore.Native.targets)
passed `--splitinit` for both controls. The shared control also passed
`--nativelib` and `--export-dynamic-symbol:__managed__Main`. The SDK
executable linked with `/ENTRY:wmainCRTStartup`. `dumpbin /symbols`
confirmed the static archive defines `wmain` with references to
`IncrementExitCode` and `__managed__Main`. `dumpbin /exports` confirmed both
names in both DLLs. The Windows signature carries `int argc` and
`wchar_t** argv`. See the Microsoft
[entry point](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/tools/aot/ILCompiler.Compiler/IL/Stubs/StartupCode/StartupCodeMainMethod.cs)
and [startup helpers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/Internal/Runtime/CompilerHelpers/StartupCode/StartupCodeHelpers.Extensions.cs).

The original input hashes matched the archive. Both generated project
manifests matched their Release IL, and native build inputs were checked
against the exported SHA256SUMS.

| SHA-256 | CustomMain | CustomMainWithStubExe |
| --- | --- | --- |
| Release IL | `f4699c27ae646511fb656fc375c94b294ed6df8fdb1bdf6431679d13ff08ec3b` | `97df5477f535a410a77e6675e814f111a72229e0912def7c59c1dc39bbb42a05` |
| Native companion | `6c3d32a40c5326ee6d94d44036229d8569a307741c4557c112e1a8c706ff81b4` | `64548a87d76aa8acaef49ab78b4479da65777abac04a69a1072925c6a2f2b53d` |
| SDK EXE or DLL | `5dfcf24451d14e544d3c8aba645afbdaab6f17554192f8d5538b4fdb2cdf9904` | `4a96310ade3da3c3fb66877db85077c382627684721e03694df70ddb30b30062` |
| Initial WindAOT EXE or DLL | `ee6975c660d62ffd36d4d5c6bd827a03a43a8fa3bfd8c4fcab08e23fcf49fb3f` | `ecaa17b039b4b57771889e3ad679253bce148d386502ff4cd39e017a4a767d31` |
| WindAOT with foreground waits | `0d5b12150df436adadf21431757b5c0acb4d711624287e45a437b846aeec174e` | `f1152024d3ec8eb6e9c0ebf048d01c228ed454ada9fc599419af39762f91eb38` |

## Native host probe

Compile [Host.cpp](../../CustomNativeMain/Host.cpp) with MSVC
`/EHsc /O2 /MT`. Archive its object as `Host.lib` and compile it again
with `/DLOAD_HOST_DLL` as an executable. Build the
[managed project](../../CustomNativeMain/Program.cs) with the two WindAOT
options above. For SDK NativeAOT use `-p:HostLibrary=<full path to Host.lib>`
for the executable, and `-p:NativeLib=Shared` for the DLL.

With no argument the host calls the same export twice. With `direct`
it enters managed Main immediately. With `race` two native threads call
the export first. All three runs on both SDK and WindAOT hosts printed
`returned to native host with 17` and returned 17. The probe checks a
single initialization, UTF-16 arguments, empty and spaced arguments,
the independent Environment snapshot and a ProcessExit handler changing
the latched Main result from 73 to 17.

Each `WIND_HOST_FAILURE` value (`module`, `export`, `main`) terminated
both SDK and WindAOT processes with `0xC0000409` before the native return
marker. The first WindAOT run wrapped the module exception in
TypeInitializationException. The SDK reported the original exception.

## Foreground threads and failure propagation

The second run enabled `WIND_HOST_THREADS=1`. The
[NativeAOT implementation](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/System.Private.CoreLib/src/System/Threading/Thread.NativeAot.cs)
sets the entry thread to background and waits for running foreground
threads. Only custom native main enables this wait in WindAOT. The
foreground count follows accepted starts, changes to `IsBackground` and
thread completion. The existing pool and task completion counts are
independent.

The probe rejects an incompatible `Start(object)` and a duplicate start.
It promotes a running background thread which waits for the Main result
and updates it from 73 to 74. A second thread moves to the background
and waits for ProcessExit. The handler checks foreground completion,
releases the second thread, joins it and sets the final result to 17.
A premature ProcessExit fails its assertion, and waiting for the
background thread before ProcessExit would hang. OS-level thread
creation failure was not forced. The native spawn exception path releases
the foreground claim through the existing completion signal.

Like [RunInitializers](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/coreclr/nativeaot/Common/src/Internal/Runtime/CompilerHelpers/StartupCodeHelpers.cs),
the hosted module initializer now propagates the original exception.
Class initializer wrapping is unchanged. A failure in the foreground
worker exposed a second issue when ProcessExit started while the worker
reported its fatal exception. Fatal completion still wakes Join callers
and now keeps normal shutdown blocked while reporting the fault.

With the thread probe enabled, both SDK controls and both final WindAOT
hosts returned 17 for the default, direct and race paths. The two WindAOT
hosts repeated the default and direct paths once and the race path three
times per GC mode. All 20 processes returned 17 after the native marker.
For each failure stage (`module`, `export`, `main`, `worker`) both SDK and
WindAOT hosts exited with `0xC0000409`. Each WindAOT log contained one
unhandled InvalidOperationException naming the expected stage and no
normal native return. Both unchanged original projects again returned
100 by default and in both GC modes.

`--custom-native-main` currently supports Windows x64 desktop
console projects. A Linux target, x86, UWP and an invalid mode were each
rejected by the CLI. CMake rejected missing `WINDAOT_NATIVE_MAIN_LIBRARY`
in executable mode. The generated `Build.ps1 -NativeMainLibrary` built
and ran the probe with spaces in the library path. The ordinary original
StartupHook program retained its hook and returned 100 in both GC modes.
The shared probe kept its DLL loaded for the life of the native process.
Unloading, repeated Main calls and other Windows targets were outside
this run.
