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
