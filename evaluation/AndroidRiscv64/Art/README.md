# RISC-V ART and JNI console regression

Run fresh ART processes on Linux to test the console JNI export in an
[AndroidRuntime](../../AndroidRuntime) APK. The Java fixture has the JNI
class name and output callback expected by the native host. It is a CLI
class. This does **not** run the APK's DEX, install an app, create an
Activity, boot Android, or establish API 35 or device compatibility.

## Reproduce

Use a fresh Linux directory, Python 3.11+, curl, debugfs, GNU readelf, a JDK
(tested with 17), Android build tools and an SDK platform. The test needs
unprivileged user and network namespaces and qemu-riscv64 with RVV 1.0, Zba,
Zbb and Zbs. Use trusted inputs. Network isolation does not restrict host
filesystem access. The working directory and executable paths should be
absolute. Set `A` to this checkout's Art directory, `QEMU` to qemu-riscv64,
`SDK` to the Android SDK and `APK` to an experimental riscv64 console build
from NDK r27d with minSdk 35.

```sh
python3 -B "$A/acquire.py" --out art-root
art() {
    python3 -B "$A/art.py" --root art-root --qemu "$QEMU" \
        --d8 "$SDK/build-tools/36.0.0/lib/d8.jar" \
        --android-jar "$SDK/platforms/android-36/android.jar" "$@"
}
art --out explicit --apk "$APK"
art --out automatic --apk "$APK" --abi auto --check-jni
```

Each call uses a new output directory. Select one or more cases with
`--cases smoke load single twice`. Smoke alone needs no APK. To diagnose
a link change, replace `--apk "$APK"` with `--native "$SO"`. That path
only tests the standalone library. Use [Probe](../Probe) separately to
verify the project, IL and packaging. Use `--trace` for a separate syscall
trace run. It sends QEMU traces to each case's stderr file, so only normal
runs require empty stderr.

## Inputs and scope

[AOSP Cuttlefish build 17174557](https://ci.android.com/builds/submitted/17174557/aosp_cf_riscv64_phone-userdebug/latest)
provides RISC-V Android 17 API 37 Bionic, ART, core JARs, the boot image
files and system libraries. Acquisition extends the pinned ranges in
[Probe/runtime.py](../Probe/runtime.py) with the offset, compressed length
and uncompressed SHA-256 in `members.json` for each additional SYSTEM file.
Only about 43 MiB is transferred. Use `--curl curl.exe` in WSL if needed,
or `--archive FILE` with the matching target_files ZIP for offline use.
debugfs reads selected regular files directly from the verified APEX
payloads. The generated root uses absolute linker paths. Keep it in place.

User mode has no Android init or linkerconfig service. The fixture
configures isolated library namespaces and the minimal public library set
from [AOSP ART buildbot](https://android.googlesource.com/platform/art/+/17abc0efe3aaf5bf18abc9de2c3c9d01f7af84d2/tools/public.libraries.buildbot.txt).
The runner checks the extracted inventory, builds a read-only DEX, starts
dalvikvm64 in interpreter mode (`-Xint`) and preserves commands, hashes,
output and process status in `report.json` and per-case logs. The test
does not require ART to execute precompiled boot code.

## Reading results

* `smoke` checks the VM, architecture and UTF-8 argument without loading
  the tested library.
* `load` adds `System.load` of the exact packaged ELF.
* `single` also invokes the actual nativeMain export, checks its return
  and the complete managed output through Java callbacks.
* `twice` also checks the expected exception on a second entry.

**The process must exit cleanly after the Java checks.** An unloadable
build can print every expected line before a worker faults as ART releases
the native library. With `--trace`, locate the library's open and first
file-backed mapping, then compare its address with the final munmap and
any SIGSEGV. Compare the same inputs and callbacks with a process-lifetime
link (`DF_1_NODELETE`). The runner records the flag and still tests actual
execution and process exit.
