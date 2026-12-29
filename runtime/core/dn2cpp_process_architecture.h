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

#if defined(_M_ARM64EC) || defined(__arm64ec__)
// The hybrid ABI is not a supported native target.
#elif defined(_M_IX86) || defined(__i386__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_X86
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "x86"
#elif defined(_M_X64) || defined(__x86_64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_X64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "x64"
#elif defined(_M_ARM) || defined(__arm__)
#if (defined(__ARM_ARCH) && __ARM_ARCH == 6) || (defined(_M_ARM) && _M_ARM == 6)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARMV6
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "armv6"
#else
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "arm"
#endif
#elif defined(_M_ARM64) || defined(__aarch64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_ARM64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "arm64"
#elif defined(__wasm32__) || defined(__wasm64__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_WASM
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "wasm"
#elif defined(__s390x__)
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_S390X
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "s390x"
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
#elif defined(__powerpc__) || defined(__ppc__) || defined(_ARCH_PPC)
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "ppc32"
#endif
#elif defined(__mips__) && defined(_MIPS_SIM) && defined(_ABIO32) && _MIPS_SIM == _ABIO32
#if defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_LITTLE_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips32le"
#elif defined(__BYTE_ORDER__) && __BYTE_ORDER__ == __ORDER_BIG_ENDIAN__
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "mips32"
#endif
#elif defined(__sparc__) && (defined(__arch64__) || defined(__sparcv9))
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "sparc64"
#elif defined(__riscv) && __riscv_xlen == 64
#define DN2CPP_PROCESS_ARCHITECTURE_ID DN2CPP_ARCH_RISCV64
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "riscv64"
#elif defined(__riscv) && __riscv_xlen == 32
// .NET 11 has no RISC-V32 Architecture enum member. Retain the RID.
#define DN2CPP_PROCESS_ARCHITECTURE_NAME "riscv32"
#endif

// .NET has no value for big-endian PPC64. An unmapped value keeps the
// query usable without reporting Ppc64le or defining another enum member.
#ifndef DN2CPP_PROCESS_ARCHITECTURE_ID
#define DN2CPP_PROCESS_ARCHITECTURE_ID (-1)
#endif
