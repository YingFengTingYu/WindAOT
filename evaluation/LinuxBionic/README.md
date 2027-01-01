# Linux Bionic (experimental four-ABI backend)

Scope: `linux-bionic-x64`, `linux-bionic-arm64`, `linux-bionic-x86` and
`linux-bionic-arm` (ARMv7 softfp), portable WindAOT BCL,
Linux process semantics without Android Java/Activity hosting. Do not confuse
Microsoft's NDK/Android command-line RID with a standalone AOSP host sysroot.
The latter uses an embedded dynamic linker and requires different CRT/linking.

## BCL input audit

At .NET 11.0.1 the four official Microsoft runtime and NativeAOT packages were
obtained from NuGet. All four passed author-signature verification against the
reviewed certificate in `net11.0.lock.json`. The existing `tools/Bcl/Audit`
compared both Bionic NativeAOT IL sets against `linux-x64`: all 180 assembly
names, metadata, IL, embedded resources, FieldRVA data and portability checks
are identical by that audit (raw PE files are not identical). Thus Bionic can
reuse the common/Linux managed layers while maintaining separate target
CoreLibs and native PAL hashes. The BCL source build uses Linux, not Android,
preprocessor conditions for each profile.

## Current preflight

NDK r27b Clang 18 x64 and arm64 compiled/linked a separate C++11 threaded,
exception and ABI test with `__BIONIC__` set and `__ANDROID__` unset. The x64
static control ran on the Linux host (`2/8/8`); the arm64 static control under
QEMU failed Bionic's TLS alignment check. Neither result establishes dynamic
WindAOT application support. The ordinary NDK dynamic ELF names
`/system/bin/linker64` and links libc.so, libm.so, libdl.so.

AOSP's separate `linux_bionic` host format uses an embedded loader instead of
PT_INTERP. At this initial preflight standalone execution, native PAL and GC compatibility remained to be
verified; do not treat NDK stubs or an Android emulator as evidence of standalone
Linux execution.

- AOSP host toolchain/source: https://android.googlesource.com/platform/build/soong/+/refs/heads/main/cc/binary.go
- Microsoft NativeAOT Bionic: https://github.com/dotnet/runtime/blob/main/src/coreclr/nativeaot/docs/android-bionic.md

## Standalone x64 host preflight

The AOSP `prebuilts/runtime` Android 15 snapshot has a **LinuxBionic host**
CRT with the actual loader embedded in its startup object, along with real
Bionic libc/libm/libdl, not just link stubs. A pinned fetcher with individual
SHA-256 checks is provided as `prepare_host_x64.py`. AOSP Android 14 and 15
host snapshots both ran a simple C executable directly on this cloud Linux
host; the Android 16/main host snapshot failed before main even for that C
control. The Android 15 snapshot ran the C++11 thread/exception/ABI control
(`2/8/8`) and a worker-thread `dlopen`/`dlsym`/`dlclose` control (`dlopen=42`)
without an Android framework or Android mounts. The CMake toolchain built and
ran the same thread probe using the host CRT and verified the embedded-linker
ELF (no PT_INTERP). This initial control is separate from the later
actual WindAOT runtime pass. `libc.so` is an actual runtime library in this fixture.

Both portable CoreLibs have now been rebuilt from the locked Microsoft source,
and the two-target pack (`2 targets`, `2 layers`, `193 files`) has been audited.
See `corelib-x64.json` and `corelib-arm64.json` for the exact hashes.

## ARM64 independent dynamic control

The Android-14.0.0_r1 official runtime APEX (not an Android framework) contains
an ARM64 Bionic libc and device dynamic linker. Running the NDK-compiled
C++11 thread/exception/ABI/dlopen control via QEMU user mode on ordinary Linux
passed twice, with `thread_exception=2 ptr=8 long=8 dlopen=42 kernel=Linux
6.18.64`. This proves the selected Bionic userspace works under Linux without
Android mounts; it does not prove the separate AOSP embedded host CRT format
on ARM64. The static NDK ARM64 control still fails the TLS alignment check;
no runtime source has been changed to hide that failure.

The detailed ARM64 control's verified source provenance, outputs and
reproducers are in `arm64-control/`. Both dynamic control runs passed.
A separate static native-TLS experiment established the alignment cause;
it does not change the dynamic toolchain or WindAOT runtime.

The first WindAOT native runtime compilation exposed that the collector's
non-Android configuration assumes pthread cancellation APIs that do not exist
in Bionic. The Bionic Linux build now selects the collector's existing
Bionic ABI path (`HOST_ANDROID=1` on the GC target only). Both x64/ARM64 GC
objects compiled after that change. The application remains Linux (no JNI or
Android host); glibc and musl compiler definitions are unchanged. Full native libraries and end-to-end results were recorded in later sections.

The first complete runtime archive builds on both targets also exposed the
Bionic lack of `pthread_setcancelstate` and robust process-shared pthread
mutexes. Child-process launch now follows its existing no-cancellation path
on Bionic; the Linux-only robust-mutex implementation is not compiled there.
The two locked Microsoft Bionic `libSystem.Native.a` archives each supply the
`SystemNative_LowLevelCrossProcessMutex_*` symbols through
`pal_crossprocessmutex_unsupported.c.o`, so the original unsupported semantics
remain available, rather than pretending robust mutex support. No Linux glibc
or musl implementation is changed. RuntimePlatform and BclAbi have both
compiled, linked, and matched the frozen output twice on native x64 and on
ARM64 QEMU Bionic userspace. The remaining regression probes were completed in the sections below.

## Four Termux ABIs (expanded scope)

The scope is now the four actual Termux software-package architectures (`arm`,
`aarch64`, `i686`, `x86_64`), not only the two Microsoft NativeAOT release RIDs.
The standalone AOSP embedded-linker host format remains x64/ARM64 only. The
32-bit exports use the NDK/device Bionic loader `/system/bin/linker` and ARMv7
softfp (NOT GNU/Linux hard-float). See
https://github.com/termux/termux-packages/wiki/Building-packages and
https://android.googlesource.com/platform/build/soong/+/refs/heads/main/android/arch.go.

AOSP Android-14.0.0_r1 official runtime APEX device userspaces for `arm` and `x86`
were fetched from the same pinned tag as the ARM64 control:
- `com.android.runtime-arm.apex`, Git blob f13b130e26c62d07b300f14cd31c7052ec105dab, SHA-256 101689ef9ba686b997e322dd641f5beda6b864dfe3225f77e9a3e35289fd2793
- `com.android.runtime-x86.apex`, Git blob 3ba82a99a1eccec0e3ceeac8fb8fdd26075b819c, SHA-256 a557ea2df50405d70a903dd1e9e53ac0c489f377534705ab95c68b7dcde8aed2

Both ran the unchanged ARM64 control's C++11 source (NDK Clang 18
`armv7a-linux-androideabi28` / `i686-linux-android28`, no Android framework,
QEMU `-L`, actual guest libc and linker) twice with exit 0:
`thread_exception=2 ptr=4 long=4 dlopen=42 kernel=Linux 6.18.64`.
This is an independent 32-bit userspace control, not WindAOT application
validation. 32-bit Linux Bionic CoreLib and PAL/GC validation followed.

## Actual 64-bit core and crypto execution

`results/x64.json` and `results/arm64.json` record six unchanged managed probes
per architecture; all **12/12** passed: RuntimePlatform, BclAbi, Portability,
LinuxFileTime64, UnixLibrary, UnixCrypto. Both architectures exercised each
probe twice and Portability with stop-the-world and incremental GC, with at
least five collections. UnixCrypto tests SHA256 and RSA sign/verify using the
portable backend; it does not prove SslStream. The x64 execution used the AOSP
host embedded loader directly on the cloud Linux CPU; ARM64 used the official
Bionic userspace under QEMU. SslStream was tested separately below.

## TLS positive interoperability (64-bit)

The existing `PortableTLS/Managed` Probe and fixture generator were used
unchanged: RSA and EC identities, TLS 1.2 and 1.3, sync and async, native-stock,
stock-native and native-native. Both modes cover payload delivery and orderly
TLS closure. Each architecture passed **24/24** cases (`tls/*-positive.log`).
The x64 AOSP embedded host CRT requires actual Bionic timezone data; the first
run without `ANDROID_TZDATA_ROOT` passed only 8/24, with the Bionic libc abort
`make_path: ANDROID_TZDATA_ROOT not set!`. Use the official Android 15 tzdata
from `platform/system/timezone` tag `android-15.0.0_r1`,
`output_data/iana/tzdata`, Git blob `7f21189a6c4cd471bd65720e9a3904966245986e`,
placed under `$ANDROID_TZDATA_ROOT/etc/tz/tzdata` in the target environment.
The environment variable is per-process, not a global trust or timezone change.
No SSL certificate verification was disabled. ARM64 device userspace needed no
host timezone override. This is positive interoperability, not comprehensive
negative certificate-policy verification.

## 32-bit BCL and native runtime construction

The locked source CoreLibs `corelib-arm.json` and `corelib-x86.json` use Linux
CoreCLR target definitions, not Android managed framework assemblies. The
four-target pack verifies 199 files in two shared layers. No official 32-bit
Linux-Bionic runtime pack is assumed: the generated project selects WindAOT's
built-in Unix PAL. TargetProfiles tests pass. Both 32-bit native runtime
archives build successfully with Bionic's actual ILP32 `time_t` and 64-bit
file offsets. The independent `time64-preflight.c` control demonstrated
`statx` and `utimensat_time64` on both AOSP Bionic device userlands via QEMU:
4,294,967,314-byte sparse file, timestamp 2,272,233,845, `sizeof(time_t)=4`.
The Linux/Bionic-only PAL now selects those kernel interfaces where available,
with checked Bionic time32 fallbacks on older kernels. Android app behavior,
glibc, musl and 64-bit Bionic PAL paths are unchanged. Actual 32-bit WindAOT regression is recorded below.

The built-in 32-bit Bionic PAL also implements the explicit unsupported named
cross-process mutex ABI from upstream `pal_crossprocessmutex_unsupported.c`
(dotnet/runtime pinned commit ee358105ac01d75539f3b08a5afd8230664af4ff). ARM32
and x86 independent native controls verified Size=1, Init/Acquire/Release/
Destroy=PAL EINVAL and IsAbandoned=false. This preserves the upstream
unsupported contract and avoids missing link symbols; it is not working
cross-process locking. The 64-bit targets still use their existing bundled
upstream PAL. Android and other Linux libc implementations are unchanged.

## Actual 32-bit application regression

The completed records `results/x86.json` and `results/arm32.json` now prove
all six unchanged managed cases per architecture in the official AOSP Bionic
userspaces via QEMU on Linux: RuntimePlatform, BclAbi, Portability,
LinuxFileTime64, UnixLibrary, UnixCrypto. Each case had two successful program
runs matching the pinned managed output (only RID/ABI-specific expected fields
vary); Portability additionally exercised STW and incremental GC with six
collections each. LinuxFileTime64 used a sparse file larger than 4 GiB and
verified the exact year-2042 UTC timestamp on both architectures using
statx/time64 kernel interfaces. Old kernels lacking these syscalls still use
the checked time32 fallback; this test does not certify time64 on old kernels.
UnixCrypto tested RSA sign/verify and SHA256. Total core/crypto result for
all four ABIs is now **24/24**, separate from positive TLS tests. The 32-bit TLS programs were tested separately below. The initial ARM32 preflight rejection of
GNU/Linux hard-float versus Bionic softfp was fixed and retried without
weakening the CPU/ABI verification.

## 32-bit TLS, fresh non-Bionic controls and final archive check

Both x86 and ARM32 Bionic device userspaces under QEMU passed the same 24
positive public SslStream TLS 1.2/1.3 cases each (logs in `tls/`). Across all
four tested ABI environments: **24/24 core/crypto and 96/96 positive TLS**.
The checked x64 Bionic runtime uses the embedded AOSP host CRT; ARM64 and both
32-bit userspaces use the actual Android Bionic device loader under QEMU on
Linux. These are not claims of testing four physical devices or all POSIX APIs.
Both final 32-bit runtime archives were rebuilt and all nine unsupported
mutex exports inspected; the independent ABI probe linked against each final
archive, ran, and returned the exact upstream EINVAL contract. Fresh x64
Linux glibc and Alpine 3.21.3 musl RuntimePlatform programs were generated
from the updated compiler and linked with rebuilt runtime sources; each
matched the original output in two runs. Their results are recorded in
`regressions/`. The musl toolchain is the previously pinned Bootlin GCC 12.3
stable-2024.02-1 (`f54778c2e50c4aa990c4b74545bb7018dec12324b89f981430f5411fd27db` archive).
These two control runs are not an exhaustive regression of all Linux architectures.

For the x64 AOSP host environment the required Android 15 tzdata is SHA-256
`a33d69cf09ab16ae8ad6e1262f14d15548bd7b5399cd10a27ad8dd919b6e764c`.
