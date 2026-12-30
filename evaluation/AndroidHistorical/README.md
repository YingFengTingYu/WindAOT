# Historical Android native ABI probes

These experiments cover C++11 and Bionic on three little-endian targets removed in NDK r17. [Android ABI guide](https://developer.android.com/ndk/guides/abis)
The standalone C++ probes here require no managed pack. For ordinary managed applications,
see the [Legacy export](../../docs/ANDROID.md), [target pack](Pack/README.md),
[toolchain tests](Toolchain/README.md) and [import checks](Imports/README.md).
The three historical ABIs have no official .NET 11 RID. Their CoreLibs are experimental builds.

For end-to-end checks, start with [the installed APK](Gradle/APK.md).
The [Bionic launcher](Gradle/DYNAMIC.md) exercises the packaged shared
object independently of Android package installation and Activity startup.

| ABI | Target API | Instruction set and calling convention | QEMU model |
| --- | --- | --- | --- |
| armeabi | 16 | ARMv5TE, EABI5 soft float | arm926 |
| mips | 16 | MIPS32, O32 hard float | 24Kf |
| mips64 | 21 | MIPS64r6, N64 hard float, NaN2008 | I6400 |

Use Python 3.11+ and an existing [NDK r16b](https://github.com/android/ndk/wiki/Unsupported-Downloads) installation.
Build with a fresh output directory. On Windows x64, for example

```powershell
python -B evaluation/AndroidHistorical/check.py build --ndk $env:ANDROID_NDK_HOME --out D:/qa/history
```

On Linux or WSL with GNU readelf and QEMU user mode, run the checks against those same files.
Use `--qemu-dir` if the emulators live outside `/usr/bin`.

```sh
python3 -B evaluation/AndroidHistorical/check.py run --out /mnt/d/qa/history
python3 -B evaluation/AndroidHistorical/check.py run --out /mnt/d/qa/history --stat
```

The build records command lines and ELF hashes in `build.json`. Both runs inspect the shared
library's target, dependencies and exported entry point. Only the static executable runs under
QEMU, three times per target. Device loading, APK installation and the managed runtime remain
separate tests. The API values select NDK headers and link libraries. QEMU uses the host kernel.

The main check writes `report.json` with thread stack discovery, TLS, exception handling, atomic
operations, clock and file results. MIPS32 needs a helper for 64-bit atomics. The MIPS static
link uses `--eh-frame-hdr` for exception unwinding. ARM uses the NDK's paired GNU C++ headers
and runtime because r16b's LLVM unwinder requires `dladdr` from a shared library.

## MIPS64 file layout

The separate `--stat` run writes `stat.json` and exits nonzero on any Bionic `fstat` mismatch.
With r16b static libc and QEMU 8.2, MIPS64 reported zero bytes for a two-byte file.
The public structure is 128 bytes with size at offset 48. The kernel structure is 104 bytes
with size at offset 56. The main check builds the runtime PAL adapter against the target
headers. It checks descriptor and path timestamps, following a link versus inspecting it,
and unchanged output on errors. The separate raw Bionic test still bypasses the adapter.
Android 8.1 Bionic also translates the N64 kernel result into public fields. [AOSP stat bridge](https://github.com/aosp-mirror/platform_bionic/blob/android-8.1.0_r1/libc/arch-mips64/bionic/stat.cpp)
The NDK's shared libc is a link stub. The observed static failure does not establish device behavior.

## Optional collector probe

Use a second output directory to exercise the vendored Unity BDWGC with its original C sources.

```powershell
python -B evaluation/AndroidHistorical/check.py build --gc --ndk $env:ANDROID_NDK_HOME --out D:/qa/history-gc
```

```sh
python3 -B evaluation/AndroidHistorical/check.py run --out /mnt/d/qa/history-gc
```

The runner reads the build manifest and checks full and incremental collection three times each.
A registered C++ worker holds a stack reference through collection. The test verifies thread-local
allocation accounting, weak clearing, finalization of referenced data and removal of an explicit
native root. It uses the collector's existing compatibility switches for unified headers, legacy
ARM signal handling and MIPS64 register spills. The separate `--stat` check requires the standard
probe. These native tests do not establish managed framework, runtime or device support.
