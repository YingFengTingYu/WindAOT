# Unity GC multi-architecture backport (reference experiment)

Base: Feature/Linux at f802ecf0. This branch is independent of main's
platform refactor. Rather than requiring BDWGC 8.2.8 for LoongArch64 and
SPARC64, backport the necessary architecture-specific collector provisions
to the existing Unity 7.7.0 collector. Keep the default collector, TLS
allocation fast path, spin locks, allocation accounting, dirty barriers
and finalizer integration. The opt-in upstream backend remains available.

## Standalone collector tests
The new `evaluation/UnityGCArchitecture/build-native.sh` compiles the Unity
collector with the regular Linux flags, including GC_THREADS,
GC_BUILTIN_ATOMIC, THREAD_LOCAL_ALLOC, USE_SPIN_LOCK, and USE_COMPILER_TLS.
The probe verifies the atomic test-and-set return contract, four worker
threads with live chained allocations/interior references, manual write
barriers, repeated explicit collections, finalization after worker exit,
disappearing links, and TLS allocation accounting. The two modes use
normal stop-the-world or incremental collection. The executable is not
a substitute for the full managed application test.

| Target | Toolchain / execution | STW | Incremental |
|---|---|---|---|
| x64 | Debian GCC 14.2, native | pass | pass |
| loongarch64 | Zig 0.15.2/Clang, glibc minimum 2.41; Debian loong64 2.44 loader, QEMU 10.0.13 | 3/3 | 3/3 |
| sparc64 | Bootlin GCC 13.3, target glibc; QEMU 10.0.13 | 3/3 | 3/3 |

SPARC: importing the assembly alone linked and started, but the multithreaded
test could hang or abort with "Unexpected state" and "Dirty bits not set up".
The same compiler's native pthread preflight passed. GCC/SPARC defines
`__GCC_ATOMIC_TEST_AND_SET_TRUEVAL=255`, while `__atomic_test_and_set`
returns a boolean; the previous collector wrapper compared that boolean
directly against 255, defeating mutual exclusion. Upstream's normalized
return mapping fixes the failure while retaining the spin lock (a diagnostic
run with a pthread mutex independently passed). The post-fix probe explicitly
asserts the return convention and passed all repeated collections. The
SPARC ELF's GNU_STACK segment is RW, not executable.

These are emulator results, not actual hardware validation or evidence
that a target-matched managed BCL is supplied. Other architectures already
worked in Feature/Linux; ARMv5, MIPS64 variants, LoongArch32 and SH4 remain
separate toolchain/runtime/GC work items. No GC disabling or unsafe assertion
suppression was used.
