# Experimental Android riscv64

This is an opt-in WindAOT target for ordinary .NET 11 IL. The
[Google RISC-V project](https://github.com/google/android-riscv64)
describes the NDK ABI as provisional. No Microsoft Android SDK capture
RID, device support or distribution channel is assumed.

* The default Gradle export still selects armeabi-v7a, arm64-v8a, x86 and
  x86_64. NDK r16b separately handles up to seven ABIs including armeabi,
  mips and mips64. Neither selects riscv64.
* Use NDK r27d (27.3.13750724) and API 35. A newer combination requires
  matching NDK metadata, CRT files and target API. The native baseline is
  little endian, 64-bit pointers, LP64D, RVC, RVV 1.0 with VLEN at least
  128 bits, Zba, Zbb and Zbs. The ELF checks also verify 16 KiB load
  alignment, Bionic dependencies, Android API notes and DF_1_NODELETE.
* Build the [private implementation pack](../AndroidHistorical/Pack/README.md#experimental-risc-v)
  from the pinned Microsoft sources. Use invariant globalization. The
  runtime reports Architecture.RiscV64 (9) and the private identifier
  `windaot-experimental-android-riscv64`. The pack contains managed IL.
  CMake builds the runtime, platform code and GC for this target.
* When mixing ABIs, specify a common minimum API of at least 35. This
  raises the minimum for **every** ABI in that APK. Use a separate project
  when shipping to older devices. Only the experimental target reads the
  private pack. Each standard ABI resolves its own installed runtime.

## Build the fixtures

Use PowerShell 7 in the repository root, a current main source build,
.NET 11, JDK 21, Gradle 9.3.1, Android SDK 36 and the NDK above. Use
a new absolute directory for `$qa` and set `$packs` to the collection
containing `riscv64/framework`. Both pack schemas are accepted. The
recorded run used schema 2 with target-built System.Runtime.Numerics.
The examples assume a Windows host. On Linux use the corresponding NDK
host directory and native tool names.

```powershell
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$env:CMAKE_BUILD_PARALLEL_LEVEL = '4'
$bt = "$env:ANDROID_HOME/build-tools/36.0.0"
$llvm = "$env:ANDROID_HOME/ndk/27.3.13750724/toolchains/llvm/prebuilt/windows-x86_64/bin"
dotnet publish src/WindAOT -c Release -o "$qa/tool"
$tool = "$qa/tool/windaot.dll"
dotnet build evaluation/AndroidRuntime -c Release -o "$qa/app-il"
dotnet build evaluation/AndroidLibraryHost/Game -c Release -o "$qa/game-il"
$app = "$qa/app-il/AndroidRuntime.dll"
$game = "$qa/game-il/Game.dll"
$opts = @('--abi','riscv64','--min-os','35','--runtime-pack',$packs,'--invariant-globalization','true')
$argv = @('--android-argument','auto','--android-argument','中文🌱')
python -B evaluation/AndroidRiscv64/check.py selection $tool $app $packs
dotnet $tool $app --android-project "$qa/console" --application-id org.windaot.runtime.riscv @opts @argv
dotnet $tool $game --android-library game --android-project "$qa/library" @opts
gradle -p "$qa/console" --max-workers=1 :app:assembleRelease
gradle -p "$qa/library" --max-workers=1 :library:assembleRelease
$apk = "$qa/console/app/build/outputs/apk/release/app-release-unsigned.apk"
$aar = "$qa/library/library/build/outputs/aar/library-release.aar"
$check = @('--min-sdk','35','--abis','riscv64')
python -B evaluation/AndroidProject/verify.py check-export "$qa/console" @check
python -B evaluation/AndroidProject/verify.py check "$qa/console" $apk @check `
    --exported --tools $bt --readelf "$llvm/llvm-readelf.exe"
Copy-Item -LiteralPath evaluation/AndroidLibraryHost -Destination "$qa/host" -Recurse
gradle -p "$qa/host" --max-workers=1 "-PwindAar=$aar" :app:assembleRelease
$hostApk = "$qa/host/app/build/outputs/apk/release/app-release-unsigned.apk"
python -B evaluation/AndroidLibraryHost/verify.py $aar $hostApk riscv64 --nm "$llvm/llvm-nm.exe"
```

The host is a separate project. It checks that a consumer receives the
exact same `libgame.so` as the AAR. To exercise the post-link checks
independently, extract `lib/riscv64/libwindaot_app.so` from the APK or
`jni/riscv64/libgame.so` from the AAR into a test directory. Run
`python -B evaluation/AndroidRiscv64/check.py elf <file> --readelf <llvm-readelf>`
with CMake on PATH. The test edits disposable copies and never loads them.

For the combined APK install the four standard implementation packs. Use
the same `$app`, `$argv` and `$packs`. Run the selection test again with
`--mixed` to exercise independent framework resolution.

```powershell
$abis = 'armeabi-v7a,arm64-v8a,x86,x86_64,riscv64'
dotnet $tool $app --android-project "$qa/five" --application-id org.windaot.runtime.five `
    --abi $abis --min-os 35 --runtime-pack $packs --invariant-globalization true @argv
gradle -p "$qa/five" --max-workers=1 :app:assembleRelease
$five = "$qa/five/app/build/outputs/apk/release/app-release-unsigned.apk"
python -B evaluation/AndroidProject/verify.py check "$qa/five" $five --abis $abis `
    --min-sdk 35 --exported --tools $bt --readelf "$llvm/llvm-readelf.exe"
```

The installer requires a signed APK. Sign a local test copy with a test key
and check the selected ABI and managed output on the target. Preserve the
unsigned original for byte comparisons.

## Verified scope

The probes use the actual packaged ELF and check the IL hash against
the export manifests. The two RISC-V user-mode tests use
[AOSP build 17174557](https://ci.android.com/builds/submitted/17174557/aosp_cf_riscv64_phone-userdebug/latest),
Android 17 **API 37**, under QEMU user mode on Linux. The NDK build
target was **API 35**. These are distinct checks.

| Layer | Observation |
| --- | --- |
| Toolchain | An explicit API 34, API 36 outside r27d, missing V and missing Zba were all rejected. CLI and MSBuild exports agreed for the same input. |
| Gradle Release | Single-ABI console APK, five-ABI console APK, AAR and consuming host APK built. The three APKs passed 16 KiB zip alignment checks. |
| [Bionic and GC](Probe/README.md) | Both APK libraries ran the console with explicit and automatic architecture detection. The AAR library initialized twice and returned 1, 2, −1, 3, 4 for the event sequence. All 14 checks including missing-library controls and traces passed. Both collectors passed 36 runs in total across full and incremental collection at VLEN 128, 256 and 512. |
| [Vector regression](Vectors/README.md) | 2,127 checks per vector length and the Windows x64 control passed. |
| [ART and JNI](Art/README.md) | The two APK libraries each passed four cases both normally and with CheckJNI. The Java DEX fixture checks Unicode output, repeat entry and clean process exit. |
| Full Android system | The combined APK selected **x86_64** on a Windows-hosted Android 16 API 36 emulator. Cold launch, same-process resume and a fresh-process restart all displayed the expected text and exit code 0. |

The earlier JNI library could print a passing result and then crash during
ART shutdown. With the same input, code and callbacks, adding
`-Wl,-z,nodelete` kept the runtime mapped until process exit. This protects
finalizers and other runtime workers. Hosts must still retain the initialized
library for the process lifetime.

**Open checks:** installation and Activity lifecycle on a RISC-V Android
system, API 35 runtime behavior and physical hardware. The RISC-V ART
fixture uses a separate DEX and never starts the APK's Activity. The
independent host APK has been checked for packaging only.
