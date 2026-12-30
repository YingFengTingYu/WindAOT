# Legacy AndroidRuntime APK acceptance

This checks an installed application. [The dynamic launcher](DYNAMIC.md) separately
checks packaged native libraries on systems without a full Android guest.

## Build once

Use the [historical packs](../Pack/README.md), NDK r16b, SDK Build Tools 37.0.0
and the [Legacy Gradle instructions](../../../docs/ANDROID.md). Set `packs` and
`work` to absolute paths. Use a fresh directory for each export.

```bash
dotnet build evaluation/AndroidRuntime -c Release --artifacts-path "$work/managed"
app="$work/managed/bin/AndroidRuntime/release/AndroidRuntime.dll"
dotnet "$app" host '中文🌱'
project="$work/seven"
windaot "$app" --android-project "$project" --ndk-version 16.1.4479499 \
  --min-os 21 --runtime-pack "$packs" --application-id org.windaot.legacy.seven \
  --abi x86,x86_64,armeabi-v7a,arm64-v8a,armeabi,mips,mips64 \
  --android-argument auto --android-argument '中文🌱'
# Set SDK, NDK and CMake paths as described in the export's BUILD.md.
gradle --offline -p "$project" assembleRelease
python3 -B evaluation/AndroidHistorical/Gradle/check.py "$project" release
apk="$project/build/outputs/apk/release/app-release-unsigned.apk"
apksigner sign --ks "$test_keystore" --out "$work/test.apk" "$apk"
apksigner verify --verbose "$work/test.apk"
```

Keep the unsigned APK and use a disposable test signing key. Verify the
signed copy preserves the contents of each original ZIP entry. The probes
below use the same signed file across all systems. The AndroidRuntime
runtimeconfig enables Invariant globalization. Its first argument `auto`
lets the process identify its ABI. The second argument must include U+1F331.

## Install, run and resume

Use a disposable emulator and its private ADB server. Point `device` at the
chosen serial. Confirm the package is absent before installing. If it is
already present, use a clean guest.

```bash
pkg=org.windaot.legacy.seven
component="$pkg/org.windaot.host.MainActivity"
device_adb() { adb -s "$device" "$@"; }
device_adb shell getprop ro.build.fingerprint
device_adb shell getprop ro.product.cpu.abilist
device_adb shell pm path "$pkg"
device_adb install "$work/test.apk"
device_adb shell pm path "$pkg"
device_adb shell dumpsys package "$pkg"
device_adb shell am start -W -n "$component"
device_adb shell dumpsys activity activities
device_adb shell ps
```

For a second ABI listed by the system, repeat on a fresh installation
with `device_adb install --abi "$abi" "$work/test.apk"`. Check `primaryCpuAbi`.
Read back the installed base APK reported by `pm path`. Match its SHA-256
to the signed file. On guests with extracted libraries, also compare
`lib/<instruction-set>/libwindaot_app.so` next to the base APK with
`lib/<abi>/libwindaot_app.so` in the APK. ARMv7 and ARMv5 share the extracted
directory name `arm`. Checking only this directory cannot tell them apart.

Record the foreground Activity, process ID and the two TextViews. Expect
`Exited with code 0`, the target row below and `AndroidRuntime PASS auto 中文🌱`.
Read the text directly with Android UI Automator if the image has no glyph
for U+1F331. An old XML serializer can also drop the surrogate pair.

```bash
device_adb shell input keyevent 3
device_adb shell dumpsys activity activities
device_adb shell am start -W -n "$component"
device_adb shell dumpsys activity activities
device_adb shell ps
device_adb shell input keyevent 4
device_adb shell dumpsys activity activities
device_adb logcat -b events -d -v threadtime
```

Check that Home puts the launcher in the foreground and resuming shows the
same text under the original process ID. Back must finish the test Activity.
Check pause, resume, finish and destroy events for this package. Finishing
an Activity can leave its process cached. On the dedicated guest, remove
only the newly installed test copy after rechecking its APK hash, verify
package absence, then close the emulator and its private ADB server.

## Recorded seven-ABI run

Application SHA-256 `dc0a3968fced340948c4c0aa858157cfafae1901d3ce7350566e0cc3bf24eaea`.
Unsigned APK SHA-256 `560226273c3674f38849af9d6419e65e9a8abd3b63db89dfe13ded2671244718`.
The tested APK was built during development of the r16b path.
Signatures, native build paths and tool versions can change these hashes.

| ABI | Guest and selection | Reported process, RID, bytes | Full APK |
| --- | --- | --- | --- |
| x86 | API 21 x86_64, explicit x86 | X86, android-x86, 4 | Pass |
| x86_64 | API 21 x86_64, default | X64, android-x64, 8 | Pass |
| armeabi-v7a | API 24 ARMv7, default | Arm, android-arm, 4 | Pass |
| arm64-v8a | API 24 ARM64, default | Arm64, android-arm64, 8 | Pass |
| armeabi | API 24 ARMv7, explicit armeabi | WindArmV5TE, windaot-experimental-android-armeabi, 4 | Pass in compatibility mode |
| mips | No matching emulator engine installed | Only tested in Bionic user mode | Unverified |
| mips64 | No matching system image or engine available locally | Only tested in Bionic user mode | Unverified |

The Intel guest used the official Android Emulator on Windows with WHPX.
ARM guests used the official Android Emulator with software translation in
Linux. Before the ARM64 launch, the emulator showed a system process
timeout dialog. Choosing Wait restored UI Automator access to the text.
The app PID and Activity events were checked again after Home and Back.
None of these runs used physical hardware. The ARMv7 guest cannot
establish ARMv5 CPU compatibility. The local default SDK catalogue listed
MIPS32 at API 16 and 17 only. Those systems are also below this APK's API 21.

A separate x86-only `--min-os 16` export with `--android-argument x86` from
the same DLL ran on API 16 and 19. Both reported width 4, exit 0 and the
same output after Home and resume. On the API 16 image the screenshot
was black. The assertion used the actual UTF-16 control text.
