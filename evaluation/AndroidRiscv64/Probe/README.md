# Android riscv64 user-mode checks

This Linux probe runs an NDK r27d API 35 C++11 executable with the RISC-V
linker and libraries from [AOSP Cuttlefish build 17174557](https://ci.android.com/builds/submitted/17174557/aosp_cf_riscv64_phone-userdebug/latest).
That build uses Android 17, **API 37**. Passing here establishes user-mode
execution with those libraries. It does not establish API 35 compatibility,
APK installation, Java/JNI lifecycle, emulator boot or physical device support.

Use Python 3.11+, curl, debugfs, GNU readelf, unshare with user/network
namespaces, and qemu-riscv64 with RVV 1.0, Zba, Zbb and Zbs. The tests use
fresh directories and trusted local builds. The network is isolated. QEMU
still uses the host kernel and can access host files.

Run in an empty working directory. Set P to the absolute path of this directory
in the checkout, NDK to the r27d root and QEMU to the qemu-riscv64 executable.
WSL can use a Windows NDK through interop. Select `--curl curl.exe` for the
download if only the Windows network path works.

```sh
python3 -B "$P/runtime.py" --out root
probe() {
    python3 -B "$P/probe.py" --ndk "$NDK" --qemu "$QEMU" --sysroot root "$@"
}
probe --out smoke
probe --out console --apk "$APK" --input "$ANDROID_RUNTIME_DLL" --project "$APP_PROJECT"
probe --out library --aar "$AAR" --input "$GAME_DLL" --project "$LIB_PROJECT"
bash "$P/collectors.sh" root "$QEMU" collectors "$NDK"
```

`collectors.sh` runs the [shared GC regression](../../UnityGCArchitecture/probe.c)
against the Unity and upstream collectors. Each uses full and incremental
collections with four threads and explicit checks for static roots, interior
pointers, write barriers, weak links and finalization. The default is three
runs of each mode at vector lengths of 128, 256 and 512 bits. Set `RUNS`
to change the repetition count. Windows NDK builds from WSL require the
checkout on a Windows drive. Use a fresh output directory on each invocation.

The downloader reads five pinned byte ranges from the official target_files
ZIP (about 3 MiB), verifies the decompressed SHA-256 hashes, and reads the
runtime and timezone APEX images without mounting them. If the online artifact
expires, pass `--archive FILE` with the same target_files ZIP. The probe checks
all eight runtime files again and records the actual shared object paths in
`report.json`. Bionic can warn about the absent generated linker configuration
in this minimal root. The exact warning is retained in the stderr logs.

The console case invokes `windaot_main` inside the packaged AndroidRuntime
library with both explicit and automatic ABI arguments. The Game case calls
`windaot_runtime_init` twice, then checks all five event results including a
GC and an invalid event. Pass `--native FILE` to also require byte identity
with a pre-packaging shared object. Each run includes a missing-library
negative control and a separate system-call trace. Use the matching WindAOT
export directory with its manifests for each package.
