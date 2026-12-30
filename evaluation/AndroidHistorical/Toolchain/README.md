# Legacy Android CMake contract

This offline probe uses the exported [AndroidLegacy.cmake](../../../src/WindAOT/templates/AndroidLegacy.cmake)
and the runtime architecture header. It compiles a C++11 shared library with a JNI export, a
64-bit atomic operation, thread-local storage and a C++ throw/catch. It checks the resulting ELF
and the NDK CRT note. No APK, emulator or device is involved.

Use Python 3.11+, CMake 3.20+, Ninja and the original Android NDK r16b (16.1.4479499)
with its Clang, GCC support tools, unified headers, static libc++ and target platform stubs.
From the repository root choose fresh output paths outside the repository and NDK.

```powershell
$probe = 'evaluation/AndroidHistorical/Toolchain/run.py'
python -B $probe --ndk $env:ANDROID_NDK_HOME --out "$env:WIND_QA_DIR/legacy-floor" --negative
python -B $probe --ndk $env:ANDROID_NDK_HOME --out "$env:WIND_QA_DIR/legacy-24" --api 24 --abi armeabi mips64
```

The first command builds each ABI serially. See `report.json`, each configure/build log
and the ABI's `elf.txt`. The negative cases cover a wrong ABI or CPU, API aliases,
64-bit API promotion, mismatched header API, missing NEON/SSSE3, Thumb on the ARMv5
probe, AVX, incorrect MIPS revision or float ABI, and missing C++ exceptions.

| ABI | Initial API | Compiler contract |
| --- | ---: | --- |
| armeabi-v7a | 16 | ARMv7-A, NEON, softfp calling convention |
| arm64-v8a | 21 | AArch64 ARMv8-A |
| x86 | 16 | i686 and SSSE3 |
| x86_64 | 21 | SSE4.2, POPCNT and CMPXCHG16B, no AVX |
| armeabi | 16 | ARMv5TE, ARM mode, soft float, private Architecture 100 |
| mips | 16 | MIPS32r1 O32 hard float, private Architecture 101 |
| mips64 | 21 | MIPS64r6 N64 hard float, NaN2008, private Architecture 102 |

All seven are little-endian. The experiment accepts exact r16b platform levels up to 27.
It rejects 20 and 25 because this toolchain remaps them to 19 and 24. These floors apply
to this native probe. The selected BCL, PAL, host and application may require later APIs.

Before `project()`, select `ANDROID_STL=c++_static`, `ANDROID_CPP_FEATURES=exceptions`,
`ANDROID_PLATFORM=android-<API>` and the ABI. Set `ANDROID_ARM_NEON=ON` for ARMv7
and `ANDROID_ARM_MODE=arm` for ARMv5. The module checks C and C++ compiler macros
because r16b sets CMAKE_SYSTEM_VERSION to 1 and CMAKE_CXX_COMPILER_VERSION to 3.8.
Its libc++.a scripts select the ABI's static runtime and ARM unwinder. The toolchain
also supplies libatomic and the MIPS r1 library path. Keep the collector-specific
definitions in runtime/CMakeLists.txt scoped to the collector target.

For armeabi, gold can copy ARMv7 attributes from stubs into the ELF. The module uses
r16b's BFD linker instead. In the tested exception-enabled image the CPU tag was v5TE
and the float calling convention was soft, but the linked unwind code included VFP
register save and restore instructions. The probe records the FP attribute. It does
not establish execution on a CPU without VFP. The compiler probes also cannot validate
the instruction requirements of arbitrary prebuilt dependencies.

## Check the linked libraries

Reuse the first command's seven minimum-API outputs. Supply an installed modern
NDK's `llvm-readelf` executable for comparison with the r16b GNU tools recorded
in each `readelf.txt`. This does not recompile, install or run the libraries.

```powershell
python -B evaluation/AndroidHistorical/Toolchain/elf.py --input "$env:WIND_QA_DIR/legacy-floor" --llvm-readelf "$env:LLVM_READELF" --out "$env:WIND_QA_DIR/legacy-elf"
```

The script checks the original SHA-256 values, then invokes the exported
[`CheckElf.cmake`](../../../src/WindAOT/templates/CheckElf.cmake) with
`-DLEGACY=ON` on the original and stripped libraries. It changes individual
fields only in temporary test copies, checks the reason for each rejection and
writes `report.json`. The checks include ARM CPU profile, NEON and float ABI,
MIPS revision, register width, float ABI and NaN mode, r16b CRT revision,
exact API, SysV hash before API 23 and PT_LOAD alignment. WindAOT keeps a
4 KiB minimum for 32-bit images and 16 KiB for 64-bit images even at older
APIs. The latter is a WindAOT build policy. It does not imply that a given
device uses 16 KiB pages. The ELF checks complement the compiler probes above,
especially for x86 ISA features and for libraries without detailed ISA attributes.
The CRT note does not establish the API level of every imported symbol or dependency.
