#pragma once

// System.Runtime.InteropServices.Architecture (.NET 11) and the RID suffix
// describe the compiled process, independently of the OS and conversion host.
#define DN2CPP_ARCH_X86 0
#define DN2CPP_ARCH_X64 1
#define DN2CPP_ARCH_ARM 2
#define DN2CPP_ARCH_ARM64 3
#define DN2CPP_ARCH_WASM 4
#define DN2CPP_ARCH_S390X 5
#define DN2CPP_ARCH_LOONGARCH64 6
#define DN2CPP_ARCH_ARMV6 7
#define DN2CPP_ARCH_PPC64LE 8
#define DN2CPP_ARCH_RISCV64 9

#if defined(DN2CPP_EXPERIMENTAL_ANDROID_ARCH)
// Private Architecture values in evaluation/AndroidHistorical/CoreLib.
// Supplying a private CoreLib never changes the ISA selected by Clang.
#define DN2CPP_ARCH_ANDROID_ARMV5TE 100
#define DN2CPP_ARCH_ANDROID_MIPS_O32 101
#define DN2CPP_ARCH_ANDROID_MIPS_N64 102
#if !defined(__ANDROID__) || !defined(__BYTE_ORDER__) || __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__
#error Experimental Android CoreLib requires a little-endian Android target
#elif !defined(__ANDROID_API__) || __ANDROID_API__ < 16 || \
    (DN2CPP_EXPERIMENTAL_ANDROID_ARCH == DN2CPP_ARCH_ANDROID_MIPS_N64 && __ANDROID_API__ < 21)
#error Experimental Android runtime requires API 16 or newer and API 21 or newer on MIPS64
#elif DN2CPP_EXPERIMENTAL_ANDROID_ARCH == DN2CPP_ARCH_ANDROID_ARMV5TE
#if !defined(__arm__) || !defined(__ARM_ARCH_5TE__) || !defined(__SOFTFP__) || defined(__ARM_PCS_VFP) || __SIZEOF_POINTER__ != 4
#error Expected Android ARMv5TE with soft float
#endif
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "armeabi"
#elif DN2CPP_EXPERIMENTAL_ANDROID_ARCH == DN2CPP_ARCH_ANDROID_MIPS_O32
#if !defined(__MIPSEL__) || __mips != 32 || !defined(_ABIO32) || _MIPS_SIM != _ABIO32 || !defined(__mips_hard_float) || \
    __mips_isa_rev != 1 || defined(__mips_nan2008) || __SIZEOF_POINTER__ != 4
#error Expected Android MIPS32r1 O32 hard float
#endif
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips"
#elif DN2CPP_EXPERIMENTAL_ANDROID_ARCH == DN2CPP_ARCH_ANDROID_MIPS_N64
#if !defined(__MIPSEL__) || __mips != 64 || !defined(_ABI64) || _MIPS_SIM != _ABI64 || !defined(__mips_hard_float) || \
    __mips_isa_rev != 6 || !defined(__mips_nan2008) || __SIZEOF_POINTER__ != 8
#error Expected Android MIPS64r6 N64 hard float with NaN2008
#endif
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips64"
#else
#error Unknown experimental Android Architecture value
#endif
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_EXPERIMENTAL_ANDROID_ARCH
#define DN2CPP_PROCESS_RID(prefix) "windaot-experimental-" prefix DN2CPP_PROCESS_ARCHITECTURE_NAME
#elif defined(_M_ARM64EC) || defined(__arm64ec__)
// The hybrid ABI is not a supported native target.
#elif defined(_M_IX86) || defined(__i386__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_X86
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "x86"
#elif defined(_M_X64) || defined(__x86_64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_X64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "x64"
#elif defined(__APPLE__) && defined(__ARM_ARCH_7K__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "armv7k"
#elif defined(_M_ARM) || defined(__arm__)
#if defined(__linux__) && !defined(__ANDROID__) && defined(__ARM_ARCH) && __ARM_ARCH == 5
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "armv5"
#elif (defined(__ARM_ARCH) && __ARM_ARCH == 6) || (defined(_M_ARM) && _M_ARM == 6)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARMV6
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "armv6"
#else
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "arm"
#endif
#elif defined(_M_ARM64) || defined(__aarch64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM64
#if defined(__APPLE__) && defined(__ILP32__)
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "arm64_32"
#else
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "arm64"
#endif
#elif defined(__wasm32__) || defined(__wasm64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_WASM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "wasm"
#elif defined(__s390x__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_S390X
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "s390x"
#elif defined(__linux__) && !defined(__ANDROID__) && defined(__loongarch__) && __loongarch_grlen == 32 && defined(__loongarch_ilp32) && defined(__loongarch_double_float)
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "loongarch32"
#elif defined(__loongarch64) || (defined(__loongarch_grlen) && __loongarch_grlen == 64)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_LOONGARCH64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "loongarch64"
#elif defined(__powerpc64__) || defined(__ppc64__) || defined(_ARCH_PPC64)
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_LITTLE_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_PPC64LE
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "ppc64le"
#elif defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "ppc64"
#endif
#elif defined(__linux__) && !defined(__ANDROID__) && (defined(__powerpc__) || defined(__ppc__) || defined(_ARCH_PPC))
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "ppc32"
#endif
#elif defined(__linux__) && !defined(__ANDROID__) && defined(__mips__) && defined(_MIPS_SIM) && defined(_ABIO32) && _MIPS_SIM == _ABIO32
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_LITTLE_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips32le"
#elif defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips32"
#endif
#elif defined(__linux__) && !defined(__ANDROID__) && defined(__mips__) && defined(_MIPS_SIM) && defined(_ABI64) && _MIPS_SIM == _ABI64
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_LITTLE_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips64le"
#elif defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips64"
#endif
#elif defined(__linux__) && !defined(__ANDROID__) && defined(__sh__) && defined(__SH4__) && defined(__SH_FPU_DOUBLE__)
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "sh4"
#elif defined(__sparc__) && (defined(__arch64__) || defined(__sparcv9) || defined(__sparc_v9__)) && defined(__LP64__)
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "sparc64"
#elif defined(__riscv) && __riscv_xlen == 64
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_RISCV64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "riscv64"
#if defined(__ANDROID__)
// The architecture value is standard. This Android implementation pack has
// a private identity so it cannot be confused with a Microsoft Android RID.
#if __ANDROID_API__ < 35 || __SIZEOF_POINTER__ != 8 || !defined(__riscv_float_abi_double) || \
    __BYTE_ORDER__ != __ORDER_LITTLE_ENDIAN__
#error Expected little-endian Android riscv64 LP64D at API 35 or later
#endif
#define DN2CPP_PROCESS_RID(prefix) "windaot-experimental-" prefix DN2CPP_PROCESS_ARCHITECTURE_NAME
#endif
#elif defined(__riscv) && __riscv_xlen == 32
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "riscv32"
#endif

// .NET 11 lacks Architecture values for several Linux targets, including
// big-endian PPC64. Retain the process identifier and return an unmapped value.
#ifndef DN2CPP_PROCESS_ARCHITECTURE_ID
#define DN2CPP_PROCESS_ARCHITECTURE_ID (-1)
#endif

#if defined(DN2CPP_PROCESS_ARCHITECTURE_NAME) && !defined(DN2CPP_PROCESS_RID)
#define DN2CPP_PROCESS_RID(prefix) prefix DN2CPP_PROCESS_ARCHITECTURE_NAME
#endif
