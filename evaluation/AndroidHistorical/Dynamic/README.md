# Load the managed Android probe through Bionic

Run the [managed build and static checks](../Managed/README.md) first. Keep each
`native/<abi>/{build.json,report.json,libhistorical.so}`. This test loads **that shared object**
through a separate PIE launcher. The launcher has no link-time dependency on the probe.

## Inputs

Use Python 3.11+, NDK r16b (16.1.4479499), GNU readelf and Linux QEMU user mode.
Supply a directory of trusted Bionic runtime files under `BIONIC_ROOT`. Each ABI needs a
matching loader, libc and libm. The NDK platform stubs are link interfaces and cannot run
this test. Bionic provides libdl inside its loader. The table gives the tested AOSP revisions
and relative paths. No platform files ship with this test.

| ABI and QEMU CPU | Application API | Bionic sources used | Files under `BIONIC_ROOT/<abi>/system/` |
| --- | --- | --- | --- |
| armeabi, arm926 | 16 | [Android 4.1.2_r1](https://android.googlesource.com/platform/bionic/+/refs/tags/android-4.1.2_r1/) | `bin/linker`, `lib/libc.so`, `lib/libm.so` |
| mips, 24Kf | 16 | [Android 4.2.2_r1](https://android.googlesource.com/platform/bionic/+/refs/tags/android-4.2.2_r1/) | `bin/linker`, `lib/libc.so`, `lib/libm.so` |
| mips64, I6400 | 21 | [Android 5.0.2_r1](https://android.googlesource.com/platform/bionic/+/refs/tags/android-5.0.2_r1/) | `bin/linker64`, `lib64/libc.so`, `lib64/libm.so` |

The MIPS32 test runs an API 16 binary on API 17 Bionic. The ARMv5TE check requires
the kernel-helper TLS path. With QEMU 8.2.2, the optimized shared libc read at
`0xffff0ff0` returned zero before startup. When building the ARM shared libc, select
the existing [Bionic helper branch](https://android.googlesource.com/platform/bionic/+/refs/tags/android-4.1.2_r1/libc/private/bionic_tls.h#90)
at `0xffff0fe0` for `__errno.c`, `pthread.c` and `libc_init_dynamic.c`.
For example, force-include the following header for just these three translation units.
Keep the rest of the shared build dynamic.

```c
#define LIBC_STATIC
#include <bionic_tls.h>
#undef LIBC_STATIC
```

## Run

From the repository root, build only the launchers. Use a fresh output directory.

```powershell
python -B evaluation/AndroidHistorical/Dynamic/check_dynamic.py build --ndk $env:ANDROID_NDK_HOME --out "$env:WIND_QA_DIR/launchers"
```

On Linux or WSL, use the same launcher and managed outputs. Set `WIND_QA_DIR` and
`BIONIC_ROOT` to their Linux paths. Add `--qemu-dir` if QEMU is outside `/usr/bin`.

```sh
ulimit -c 0
python3 -B evaluation/AndroidHistorical/Dynamic/check_dynamic.py run \
    --native "$WIND_QA_DIR/native" --launchers "$WIND_QA_DIR/launchers" \
    --sysroots "$BIONIC_ROOT" --out "$WIND_QA_DIR/dynamic"
```

Each ABI gets a fresh QEMU `-L` tree containing only the three platform files, launcher
and probe. The runner checks ELF architecture, dependencies, hashes and the recorded
static result. The launcher uses `dlopen(RTLD_NOW)`, resolves both exports, checks that
they share one image and calls `historical_probe`. Three clean runs and a syscall trace
must match the nine original output lines and exit zero. A missing-library control must
exit 98 without any probe output. ARM also runs with `vfp=off`.

Keep each `report.json`, stdout and stderr. QEMU uses the host kernel and may read
host pseudo-files. Use trusted code only. This covers the executed paths and ABI contracts.
Device deployment, APK startup, exception paths and full BCL support need separate evidence.
