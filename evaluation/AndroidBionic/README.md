# Android Bionic ABI probes

Use Python 3.11+, an x86-64 Windows or Linux NDK installation and Linux QEMU user-mode
executables named `qemu-arm`, `qemu-aarch64`, `qemu-i386` and `qemu-x86_64`. This check
builds C++11 probes for the four Android ABIs with API 24 as their minimum target.
It downloads nothing and uses neither a device nor adb.

Run the build on the NDK host with a fresh output directory. For example, in PowerShell

```powershell
python -B evaluation/AndroidBionic/check.py build --ndk $env:ANDROID_NDK_HOME --out D:/qa/bionic
```

Run the second step on Linux against that same directory. For a Windows build shared with WSL

```sh
python3 -B evaluation/AndroidBionic/check.py run --out /mnt/d/qa/bionic --qemu-dir /usr/bin
```

The default probes statically link Bionic. ARM static executables using newer NDK archives
can already contain ELF thread-local storage when targeting API 24. The small
`static_tls.S` input supplies the alignment required by Bionic on ARM and ARM64. It adds
no data or functions. Android's [startup code](https://android.googlesource.com/platform/bionic/+/refs/heads/main/libc/arch-common/bionic/crtbegin.c)
provides this alignment for targets starting with API 29.

## Optional dynamic loading

Add `--dynamic` when building and `--runtime /path/to/runtime` when running to test
loading the generated `librecord.so`, a native callback and a by-value structure return.
Supply trusted Android runtime files in the following layout.

| Directory under runtime | Loader | Libraries in the same directory |
| --- | --- | --- |
| armeabi-v7a, x86 | linker | libc.so, libdl.so, libm.so |
| arm64-v8a, x86_64 | linker64 | libc.so, libdl.so, libm.so |

Use matching files from the same system build. The [AOSP runtime APEX packages](https://android.googlesource.com/platform/prebuilts/runtime/+/refs/heads/main/mainline/runtime/apex/)
place the loaders under `bin` and the libraries under `lib/bionic` and `lib64/bionic`.
The NDK's [system stubs](https://android.googlesource.com/platform/ndk/+/ndk-r27-release/docs/BuildSystemMaintainers.md)
are link-time interfaces only. The runner checks the actual path of the loaded libc.

`build.json` records the compiler commands and ELF hashes. `passed.json` records the
observed layouts, guest output, emulator versions, host kernel and optional runtime
hashes. Both modes use Linux host system calls. The target API level and the supplied
Bionic version are independent. These checks cover native code and leave ART, JNI,
device linker namespaces, framework services and APK installation to separate tests.
