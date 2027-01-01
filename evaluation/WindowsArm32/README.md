# Experimental win-arm

This uses `--platform windows --target arm32`, RID `win-arm`, Microsoft ARMNT,
ILP32, little endian and the Windows CRT. Native pointers, C long and NFloat
are 32 bits. The Windows CoreLib is built separately using the upstream
`TARGET_ARM` branch. Linux hard-float and Android ARM packages have different
platform contracts. The upstream [Windows ARM32 ABI](https://learn.microsoft.com/en-us/cpp/build/overview-of-arm-abi-conventions?view=msvc-170)
requires Thumb-2, VFPv3-D32 and NEON. Code addresses have bit zero set.
Windows uses eight-byte stack alignment. The vector carriers preserve their
width and use the eight-byte alignment from the [ARM CoreLib definition](https://github.com/dotnet/runtime/blob/ee358105ac01d75539f3b08a5afd8230664af4ff/src/libraries/System.Private.CoreLib/src/System/Runtime/Intrinsics/Vector128.cs).

## Deployment boundary

The desktop export defaults to Windows 8 (6.2). Explicit `--min-os` values
are `6.2`, `6.3` and `10.0`. The build checks the linked image against the
requested version, including its PE headers and known imports. It requires an OS
that permits the particular ARM32 process, implements its imports and can run
AArch32 code. Neither the PE version nor the SDK import libraries prove that
such a configuration exists on a given device. Microsoft's [package architecture guide](https://learn.microsoft.com/en-us/windows/msix/package/device-architecture)
covers historical Windows 10 ARM UWP packages. [Current Windows on Arm](https://learn.microsoft.com/en-us/windows/arm/arm32-to-arm64)
has removed AArch32 support on newer systems. Use `win-arm64` on those devices.

[Windows RT 8.1](https://learn.microsoft.com/en-us/lifecycle/products/windows-rt)
reached end of support on 2023-01-10. Its desktop signing policy can prevent
an ARMNT program from starting even when all of its imports are present.
The desktop export does not generate a Windows RT Store package, UWP activation entry
or signature. Win32 desktop API availability must be
checked separately from [UWP APIs](https://learn.microsoft.com/en-us/uwp/win32-and-com/win32-apis).
For example, building the desktop PAL with `WINAPI_FAMILY_APP` revealed dependencies
on `BindIoCompletionCallback`, `CoWaitForMultipleHandles` and `SearchPathW`.
Keep package identity, signing, capability and OS restrictions in force.

## Reproduce the build

Use a licensed Visual Studio 2022 v143 x64-to-ARM developer shell with the
[C++ ARM tools and CMake](https://learn.microsoft.com/en-us/visualstudio/install/workload-component-id-vs-build-tools?view=vs-2022),
Ninja, Python 3.10+ and the .NET 11 SDK. Use an SDK with `um/arm` and
`ucrt/arm` libraries. This test used cl/link 19.44/14.44.35230, CMake 4.3.1
and signed [SDK 10.0.22621.3233 ARM libraries](https://www.nuget.org/packages/Microsoft.Windows.SDK.CPP.arm/10.0.22621.3233)
with the corresponding SDK headers, rc and mt. The SDK 26100 installed here
lacks ARM32 libraries. The [SDK lifecycle table](https://learn.microsoft.com/en-us/windows/apps/windows-sdk)
lists the older 22621 kit as out of support. Keep legacy tools isolated. The
repository does not redistribute SDK or MSVC components. The build uses the
installed [locked bundle](../../tools/Bcl/README.md) including `win-arm`.
For a separate trusted `win-arm` implementation pack, add
`-ExternalRuntimePack <directory>` to either invocation below.

From the repository root, set `$sdkArm` to the actual ARM import library directory.

```powershell
$sdkArm = "${env:ProgramFiles(x86)}\Windows Kits\10\Lib\10.0.22621.0\um\arm"
./evaluation/WindowsArm32/Build.ps1 -Tool ./artifacts/tool/windaot.dll -Out ./artifacts/win-arm-check -SdkArm $sdkArm -Jobs 3
```

The script builds the same IL used on the other Windows targets, exports
a clean project, links the application with Unity GC, compiles the independent
C++ DLL and records `native/static.json`. [check_pe.py](check_pe.py) reads
[PE/COFF](https://learn.microsoft.com/en-us/windows/win32/debug/pe-format)
and [ARM exception tables](https://learn.microsoft.com/en-us/cpp/build/arm-exception-handling?view=msvc-170).
It checks code pointers, the target receipt, mapped sections, DLL exports,
import names and the link map. [Reject.cmake](Reject.cmake) checks eleven
wrong-machine, image-kind and deployment cases. [Delay.cmake](Delay.cmake)
independently consumes a native asset manifest to force a delayed import.
The C# probe normally uses runtime resolution. Retain the SDK version warnings,
including the four kernel32 Rtl imports whose exact OS export floors remain
unverified.

The [clang-cl](https://clang.llvm.org/docs/UsersManual.html) frontend can
also compile this small C++11 ABI DLL with `--target=armv7-pc-windows-msvc`
and link.exe. Clang 18.0.4 was verified for the DLL using only C headers.
The 14.44 STL requires Clang 19+ for full C++ builds. Only MSVC built the full
application here.

## Optional Windows 10 AppContainer DLL

Use the same developer shell with the v143 ARM Store libraries installed.
Keep the output separate from the Win32 executable.

```powershell
./evaluation/WindowsArm32/Build.ps1 -Tool ./artifacts/tool/windaot.dll -Out ./artifacts/win-arm-store -SdkArm $sdkArm -Jobs 3 -AppContainer
```

This produces a pair of native ARMNT DLLs for a separately packaged UWP host.
The generated project selects this mode through `CMAKE_SYSTEM_NAME=WindowsStore`,
`CMAKE_SYSTEM_VERSION=10.0` and a fresh Ninja build. It reuses the win-arm
locked IL and builds a separate PAL with `WINAPI_FAMILY_APP`,
[WindowsApp.lib](https://learn.microsoft.com/en-us/uwp/win32-and-com/win32-apis),
[/APPCONTAINER](https://learn.microsoft.com/en-us/cpp/build/reference/appcontainer-windows-store-app?view=msvc-180)
and the [dynamic Store CRT](https://learn.microsoft.com/en-us/cpp/c-runtime-library/windows-store-apps-the-windows-runtime-and-the-c-run-time?view=msvc-170).
The test DLL exports one extra wrapper for the OS thread ID. It avoids a
runtime lookup of a desktop DLL. Package both libraries, their notices and
the matching Microsoft VCLibs ARM framework dependency in the host.

* Export explicitly with `--min-os 10.0 --invariant-globalization true --tls-provider disabled`
  and configure `-DDN2CPP_USE_CURL=OFF`. Incompatible settings, prebuilt
  runtimes and external link overrides are rejected. The experiment validates
  neither networking nor non-invariant globalization.
* The app PAL limits native search to bare names and
  [LoadPackagedLibrary](https://learn.microsoft.com/en-us/windows/win32/api/winbase/nf-winbase-loadpackagedlibrary).
  Desktop search flags, launching child processes, binding overlapped callbacks
  and blocking on external handles from an STA are unsupported. The SDK hides
  both COM pumping waits for the app family. Use an MTA worker.
* For device admission, activate a properly signed host on a system supporting
  ARM32 UWP packages. On an MTA worker call the exported `int main(int, char**)`
  once with two arguments, the program name and `win-arm`. Check a zero return,
  capture diagnostics and keep the runtime loaded for the process lifetime.
  Verify both GC settings in separate launches. Record the OS build, package
  identity, runtime dependency and certification results.

The static gate checks the AppContainer flag, subsystem, Thumb exports and
unwind table. It matches each DLL and imported name against the ARM SDK
and Store CRT import libraries, with SHA-256 receipts. Six rejection tests
cover mislabelled DLLs, wrong architecture and the Windows 10 AppContainer floor. This leaves
dynamic resolution, per-build API availability and package eligibility for
device testing. The DLL test does not build an AppX.

## Admission on a compatible device

Copy `native/bin` intact to an authorized test environment. Run the following
on the target if the Win32 app model and shell are available.

```powershell
foreach ($mode in '0','1') {
    $env:DN2CPP_GC_INCREMENTAL = $mode
    ./WindowsArm32.exe win-arm
    if ($LASTEXITCODE) { throw "Failed with GC mode $mode" }
}
```

Require all ten checks and `PASS Windows ABI win-arm`. They cover target
identity, scalar widths, 64-bit bit scans, vector arguments, pointer and
double alignment, VFP and stack arguments, a homogeneous float aggregate,
a native callback, thread statics, 64-bit volatile and interlocked operations,
exception filters, finally and a linked object graph across collections.
Use an external timeout. Record device, OS build, architecture, output and
image hashes. Separately export [BclAbi](../BclAbi) and run
[check_native.py](../RuntimePacks/check_native.py) on that same device.

| Local verification | Result |
| --- | --- |
| Rebuild fixed-source win-arm CoreLib in two independent directories | Identical SHA-256 `aae9c8cc77eab38dc4de51eb2fd4927917fc53a7abd05d6c66c1c8350586aa82` |
| 32 source profiles / nine raw controls | Pass, including relocation and negative selection |
| BclAbi on win-arm | Locked, external and no ILDiet static checks. MSVC linked, 115 direct imports, 2,817 unwind entries |
| WindowsArm32 probe on win-arm | MSVC linked for 6.2 with 118 direct imports and 2,882 unwind entries. Independent DLL has four Thumb exports |
| WindowsStore ARM32 DLLs | BclAbi linked with 174 imports and 1,960 unwind entries. WindowsArm32 linked with 181 imports and 2,015 unwind entries. Test DLL has five Thumb exports |
| Native controls | Stock .NET x64 passed. WindAOT x64 and x86 passed with GC mode 0 and 1. ARM64 cross-linked |
| Windows 10 ARM32 build 15035 under QEMU | The default 6.2 desktop ABI probe passed all ten checks with incremental GC both off and on. WindowsFinalizers passed with the default and explicit 6.2, 6.3 and 10.0 targets |
| Windows RT 8.1 under QEMU | Code Integrity event 3033 blocked both a native ARMNT control and WindAOT desktop probes before entry. Windows RT 8.0 execution remains untested |
| Packaged activation | Store 8.1 and UWP AppX builds were cross-compiled. Deployment on these guests has not yet reached activation |
