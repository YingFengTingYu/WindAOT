# Run a packaged Legacy AndroidRuntime shared library under Bionic

This test exercises `windaot_main` through the [C++11 launcher](../../AndroidLauncher/launcher.cpp).
It runs the **bytes extracted from the APK** in QEMU user mode. It checks the
native entry point and the [AndroidRuntime](../../AndroidRuntime/Program.cs) probe,
including UTF-8 arguments, ABI identity, layout, GVM dispatch, threading and file I/O.
It does not install an APK or test ART, Java, JNI, activities, permissions, an
Android kernel, package signatures or an actual device. Use trusted test inputs.

## Prepare the inputs

Use Python 3.11+, NDK r16b (16.1.4479499), two completed Legacy Invariant
AndroidRuntime Release projects from the same DLL and separate fresh report
directories. Keep the export manifests, `build/native/release/<abi>/lib/` and
`build/outputs/apk/release/app-release-unsigned.apk`. Run the existing package
check for each project before cleaning its native output. For example, on Windows:

```powershell
python -B evaluation/AndroidHistorical/Gradle/check.py $env:PROJECT16 release
python -B evaluation/AndroidHistorical/Gradle/check.py $env:PROJECT21 release
python -B evaluation/AndroidHistorical/Gradle/dynamic.py build --ndk $env:NDK_R16B --out $env:LAUNCHERS
```

The last command compiles only a small PIE per ABI, with exceptions and RTTI
disabled, and links libdl. Each `<abi>/proof.json` pins the launcher, source,
Clang and commands. Keep the same launcher source bytes on both hosts.

On Linux put GNU readelf, CMake 3.20+ and the QEMU user emulators on PATH.
Supply the matching Bionic linker, libc and libm following the
[dynamic runtime instructions](../Dynamic/README.md), including the ARM TLS
helper. Only these three runtime files are copied from each sysroot. Bionic
provides libdl inside its loader. The runner uses a fresh temporary root and
deletes its copies after each case, leaving reports and logs.

| APK selection | ABI | NDK API | QEMU CPU | Tested Bionic |
| --- | --- | ---: | --- | --- |
| Three ABIs | armeabi | 16 | arm926, also arm926 with VFP off | Android 4.1.2 |
| Three ABIs | mips | 16 | 24Kf | Android 4.2.2 (API 17) |
| Seven ABIs | mips64 | 21 | I6400 | Android 5.0.2 |

For the strict MIPS64 test supply the Android 5.0.2 data file
`/system/usr/share/zoneinfo/tzdata`. For example, a raw ext4 SDK system
image can be read with debugfs in its default read-only mode. Use a fresh
directory, keeping all system data outside the repository.

```bash
mkdir "$QA/zone"
debugfs -R "dump /usr/share/zoneinfo/tzdata $QA/zone/tzdata" "$SYSTEM_IMAGE"
sha256sum "$QA/zone/tzdata"
```

The tested SDK API 21 default x86_64 revision 5 image reported Android 5.0.2
LSY66K/4174711. Only the architecture-independent tzdata2014g file was used
with the MIPS64 Bionic root (566837 bytes, SHA-256
`39d912cc250447fddb069d7c19823a6db0050c8d93d85d438636be14795c6aea`).
This exercises the lookup under UTC. It cannot establish general timezone
correctness. Without this file, a minimal root can report missing UTC, GMT
and posixrules. The strict check rejects those diagnostics. To reproduce the
minimal-root case separately, replace `--tzdata ...` with
`--allow-missing-tzdata`. This allows only that exact three-line diagnostic
on MIPS64 and records it in the report.

## Run from the repository root on Linux

Use Linux paths for all inputs. Set `PROJECT16`, `PROJECT21`, `LAUNCHERS`,
`BIONIC_ROOT`, `DLL` (original AndroidRuntime.dll), `QA` and the two
independently recorded APK SHA-256 values. A pinned `--input-sha256` can
replace `--input`. For these probes use the exact native API in the table.

```bash
ulimit -c 0
test_script=evaluation/AndroidHistorical/Gradle/dynamic.py
common=(--input "$DLL" --sysroots "$BIONIC_ROOT" --launchers "$LAUNCHERS" --trace)
python3 -B "$test_script" run "${common[@]}" --project "$PROJECT16" --apk-sha256 "$APK16_SHA" --abi armeabi --no-vfp --out "$QA/arm"
python3 -B "$test_script" run "${common[@]}" --project "$PROJECT16" --apk-sha256 "$APK16_SHA" --abi mips --out "$QA/mips"
python3 -B "$test_script" run "${common[@]}" --project "$PROJECT21" --apk-sha256 "$APK21_SHA" --abi mips64 --tzdata "$QA/zone/tzdata" --out "$QA/mips64"
```

The runner checks the input hash in both manifests, ABI profile, APK member
identity against the matching native output, the exported ELF checks, required
symbols and the host's NDK note. It passes the explicit ABI and `中文🌱`
to the native entry point. This bypasses Java argument delivery. Three runs
must each exit 0 with exact UTF-8 output and empty stderr in strict mode.
The missing-library control must exit 127 with a matching dlopen error and
empty stdout. The optional trace also requires successful guest opens of the
library, libc, libm and any provided tzdata. See `report.json` and each run's
raw stdout and stderr. Host readelf diagnostics are recorded separately.

Use `--probe IntegerProbe` with the [Numerics test](../Numerics/README.md)
and its original DLL instead of AndroidRuntime. This additional mode
checks the printed native pointer size and `integer-ok`. It uses the same
launcher, ELF checks and negative control.

An API 16 MIPS32 binary on API 17 Bionic leaves API 16 execution unverified.
The VFP-disabled ARM run covers only paths reached by this test. It does not
establish VFP-free exception handling throughout the runtime.
