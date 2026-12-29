# Historical Android POSIX checks

Use an existing Android NDK r16b (16.1.4479499) with the API 16 ARM and MIPS
platforms and the API 21 MIPS64 platform. Build on Windows or Linux x64
with Python 3.11 or newer. Choose a fresh output directory.

```sh
python -B evaluation/AndroidHistorical/Pal/check_pal.py build --ndk /path/to/android-ndk-r16b --out /path/to/pal
```

Run on Linux with GNU readelf and QEMU user-mode emulators. The test creates
a private temporary directory. Use a local Linux filesystem that supports
inotify and fallocate with KEEP_SIZE for TMPDIR, including under WSL.

```sh
TMPDIR=/tmp python3 -B evaluation/AndroidHistorical/Pal/check_pal.py run --out /path/to/pal --qemu-dir /usr/bin
```

The driver compiles all POSIX C++ units. It links the exercised sections into
both a shared object and a static Bionic program. It checks ELF attributes,
imports and fingerprints, then runs each static program three times. Only
the mount table is redirected to a test fixture. File and socket operations
use the Linux host kernel. On MIPS O32 before API 21 the advice call must
return ENOTSUP without changing errno.

The results are in `build.json` and `report.json`. The shared object receives
link and ELF checks only. This test does not execute an APK, a managed application,
the Android kernel or C++ exception unwinding.
