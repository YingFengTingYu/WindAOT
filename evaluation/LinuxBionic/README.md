# Linux Bionic (work in progress)

Scope: `linux-bionic-x64` and `linux-bionic-arm64`, portable WindAOT BCL,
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
PT_INTERP. Standalone execution, native PAL and GC compatibility remain to be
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
ELF (no PT_INTERP). This is a genuine host-environment control, not yet a
WindAOT runtime pass. `libc.so` is an actual runtime library in this fixture.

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
Android host); glibc and musl compiler definitions are unchanged. Full native
libraries and end-to-end application tests are still in progress.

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
ARM64 QEMU Bionic userspace. The remaining regression probes are running.
