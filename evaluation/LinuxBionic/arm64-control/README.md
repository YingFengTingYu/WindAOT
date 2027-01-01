# ARM64 Bionic standalone Linux preflight

This is a **device Bionic userspace ABI** under ordinary Linux QEMU-user, NOT Google's AOSP `linux_bionic` host ABI with embedded linker. No Android kernel, Framework, ART, device emulator, `/system` or `/apex` mount was needed. `/system/bin/linker64` exists only under QEMU's interpreter prefix, symlinked to the official extracted device ELF. The host is Linux 6.18.64. Linker warning for absent `/linkerconfig/ld.config.txt` is expected; fallback worked.

## Provenance: official AOSP Android-14.0.0_r1 runtime APEX

- Source https://android.googlesource.com/platform/prebuilts/runtime/+/refs/tags/android-14.0.0_r1/mainline/runtime/apex/com.android.runtime-arm64.apex?format=TEXT
- Git blob SHA1 `9f0ef2ac58d7ae42c57075ed3f7f7886ef8f0744`, verified using `git hash-object runtime.apex`.
- Runtime APEX SHA256 `ff417b36a48f2bd25dfcc99a576959dd70b625c958ca9cfffe8e417118738625` (11,157,504 bytes).
- The extracted runtime is not stored in this repository; reproduce it as shown below.

Reproduce in a new work directory using included readext4.py (minimal extents parser for this validated APEX, no OS mount):

```sh
curl -fsSL 'https://android.googlesource.com/platform/prebuilts/runtime/+/refs/tags/android-14.0.0_r1/mainline/runtime/apex/com.android.runtime-arm64.apex?format=TEXT' | base64 -d > runtime.apex
printf '%s  %s\n' ff417b36a48f2bd25dfcc99a576959dd70b625c958ca9cfffe8e417118738625 runtime.apex | sha256sum -c -
unzip -p runtime.apex apex_payload.img > payload.img
python readext4.py payload.img rootfs
mkdir -p rootfs/system/bin
ln -s ../../bin/linker64 rootfs/system/bin/linker64
```

Alternative extraction: Linux e2fsprogs debugfs `dump /bin/linker64 <output>` etc. This APEX payload contains `lib64/bionic/{libc,libm,libdl,libdl_android}.so` and `lib64/libc++.so`.

## Dynamic native preflight

NDK r27b (Clang 18 from an extracted NDK LLVM toolchain), target aarch64-linux-android28, `-U__ANDROID__`. This is a C++11 device-target link using the Bionic ABI but not Android framework calls. The test covers `pthread_getattr_np`/stack retrieval on a newly created standard thread, std::atomic, exception throw/catch, LP64 sizes, dlopen/dlsym/dlclose of an independently-built shared library, and uname. The binary and library `DT_NEEDED` include only `libm.so`, `libdl.so` and `libc.so`; no glibc or musl loader/libc. `PT_INTERP` uses `/system/bin/linker64`, QEMU `-L` supplies the interpreter from this rootfs and `-E LD_LIBRARY_PATH` supplies actual device libraries. No native execution claims for ARM64 are made (QEMU user simulation on Linux).

```sh
NDK=/tmp/ndk-bionic/bin
QEMU=/path/to/qemu-aarch64
"$NDK/clang" --target=aarch64-linux-android28 -U__ANDROID__ -shared -fPIC probe-lib.c -o probe-lib.so
"$NDK/clang++" --target=aarch64-linux-android28 -U__ANDROID__ -std=c++11 -fPIC -static-libstdc++ probe.cpp -o probe
for attempt in 1 2; do
  "$QEMU" -L "$PWD/rootfs" -E LD_LIBRARY_PATH="$PWD/rootfs/lib64/bionic:$PWD/rootfs/lib64" "$PWD/probe" "$PWD/probe-lib.so"
done
```

Two independent runs gave the exact same output, both exit 0:

```
thread_exception=2 ptr=8 long=8 dlopen=42 kernel=Linux 6.18.64
```

A separate simpler threaded C++ control `/tmp/bionic-aarch64` also returned `2/8/8`, exit 0 for both QEMU `-L` and direct device linker invocation:

```sh
D=/tmp/bionic-arm64-qa/rootfs
"$QEMU" -E LD_LIBRARY_PATH="$D/lib64/bionic:$D/lib64" "$D/bin/linker64" /tmp/bionic-aarch64
```

## Diagnostic static control: TLS alignment

The unrelated initial static control failed before main: executable TLS segment alignment 8, requires 64 for ARM64 Bionic. With explicit aligned C++ thread_local storage and `-fno-emulated-tls`, the NDK emits native TLS alignment 0x40 (instead of default emulated TLS at Android API28). A simple isolated test passed for APIs 28, 29 and 34. This is NOT a recommendation to globally turn off emulated TLS for old system targets; it only establishes a cause/workaround for the standalone static preflight. Dynamic device Bionic route above already works without the flag.

```sh
for api in 28 29 34; do
 "$NDK/clang++" --target=aarch64-linux-android$api -U__ANDROID__ -std=c++11 -fno-emulated-tls -static tls.cpp -o tls$api
 readelf -lW tls$api | grep TLS
 "$QEMU" ./tls$api
done
```

All three printed `1 7`, exit0, PT_TLS p_align=0x40. Ordinary dynamic target with NDK defaults did not need this.
