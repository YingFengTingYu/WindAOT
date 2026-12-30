# Linux atomic and futex checks

Compile the two C++11 probes with the target compiler and run the resulting
executables on Linux or under QEMU user mode with the target glibc. For example,
from the repository root with Debian cross packages installed, run

```bash
set -eu
p=evaluation/LinuxAtomicCapabilities
out=$(mktemp -d)
cxx=powerpc-linux-gnu-g++
"$cxx" -O2 -std=c++11 -pedantic-errors -pthread "$p/probe.cpp" -o "$out/atomic" -latomic
"$cxx" -O2 -std=c++11 -pedantic-errors -pthread "$p/futex.cpp" -o "$out/futex"
timeout 30 qemu-ppc -L /usr/powerpc-linux-gnu "$out/atomic"
timeout 30 qemu-ppc -L /usr/powerpc-linux-gnu "$out/futex"
```

Try linking the atomic probe without `-latomic` first when identifying a new
toolchain. The runtime checks whether 64-bit operations link directly and
retries with the target atomic library if needed. Compile-time and run-time
lock-free checks for integers and pointers cover the stricter requirements
of signal handlers and GC slots. The program also checks the representation
of both kinds of slots, then performs real 64-bit updates.

The futex probe calls the PAL helper. A wait with an unequal comparand must
return `EAGAIN` and a wake with no waiters must return zero. These operations
use a null timeout, including on RISC-V ILP32 with only `SYS_futex_time64`.
Timed waits would need their own timespec conversion.

## ARMv5TE/ARMv5TEJ GNU/Linux

The Bootlin 2024.02-1 ARMv5 EABI glibc toolchain (GCC 12.3, glibc 2.39)
reports int and pointer lock-free macros as 1 (sometimes), despite the
aligned word instances returning true from the runtime query. The stock
preflight rejected this because interruptible/suspendable slots require
an unconditional guarantee. The verified libgcc ARMv5 word operations
call Linux's kuser_cmpxchg (0xffff0fc0) and kuser_memory_barrier
(0xffff0fa0); they do not use libatomic's lock-based 64-bit emulation.
The same special word implementation used by Android armeabi can be
used for little-endian ARMv5 EABI glibc. A kernel without the kuser
helpers is not compatible with this toolchain; further real-kernel
testing is still needed.

```bash
cxx=arm-buildroot-linux-gnueabi-g++
root=$("$cxx" -print-sysroot)
p=evaluation/LinuxAtomicCapabilities
out=$(mktemp -d)
"$cxx" -march=armv5te -mfloat-abi=soft -O2 -std=c++11 -pedantic-errors -pthread "$p/probe.cpp" -o "$out/atomic" -latomic
"$cxx" -march=armv5te -mfloat-abi=soft -O2 -std=c++11 -pedantic-errors -pthread "$p/signal.cpp" -o "$out/signal"
timeout 60 qemu-arm -cpu arm926 -L "$root" "$out/atomic"
timeout 60 qemu-arm -cpu arm926 -L "$root" "$out/signal"
g++ -O2 -std=c++11 -pedantic-errors -pthread "$p/signal.cpp" -o "$out/signal-x64"
timeout 60 "$out/signal-x64"
```

The native atomic and futex probes passed on QEMU 10.0.13 ARM926. The new
signal test also passed three times on ARM926 and three times on native
Linux x64: 512 directed signals, no coalescing, and correct balance/flags
under interrupted word operations. This is the preflight only, not
managed-app/GC architecture acceptance.
