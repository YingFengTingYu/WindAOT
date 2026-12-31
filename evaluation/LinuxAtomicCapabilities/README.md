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

## Atomic link regression

To test the [runtime's actual link check](../../runtime/cmake/dn2cpp_atomics.cmake),
configure this directory with the same toolchain and flags as the application.
For cross builds supply the usual CMake toolchain file and set
`CMAKE_CROSSCOMPILING_EMULATOR` to a command list such as
`qemu-riscv64;-L;/path/to/sysroot` for CTest. The configure step only links.

```bash
out=$(mktemp -d)
cmake -S evaluation/LinuxAtomicCapabilities -B "$out" -G Ninja -DCMAKE_BUILD_TYPE=Release
cmake --build "$out" --verbose
ctest --test-dir "$out" --output-on-failure
```

The check links 8-, 16-, 32- and 64-bit operations into an executable even
when other [CMake checks](https://cmake.org/cmake/help/latest/module/CheckCXXSourceCompiles.html)
use static libraries. It includes the thread dependency and retries with
`atomic` only after a link failure. On Linux, failure of both links stops
configuration. Compile-time and run-time lock-free checks for integers and
pointers still apply to signal and GC slots. The executable checks their
representation and performs wide, byte and halfword updates.

[Local results on 2026-12-31](link-20261231.json) include x64 and RISC-V64
GCC 13.2 direct links. RISC-V64 GCC 12.3, RISC-V32 GCC 13.3, ARMv6 and
little-endian MIPS32 GCC 13.2 required an explicit library. All six probes
ran. On [Bootlin riscv64-lp64d stable 2024.02-1](https://toolchains.bootlin.com/releases_riscv64-lp64d.html)
the word and doubleword operations link directly but subword operations need
helpers. With this compiler, adding `-pthread` also supplies the library
implicitly. Reconfiguring the same directory with and without this flag
changed the decision in both directions. Placing an empty `libatomic.a` first
on the search path without `-pthread` reproduced the configuration error.

One local Release build of [BclAbi](../BclAbi) was used for both the x64
Linux CoreCLR 11.0.1 control and `--platform linux --target riscv64
--invariant-globalization true`. The exported project used the above Bootlin
toolchain, C++11 and `-DDN2CPP_USE_CURL=OFF`. A second build directory
imported the first build's `dn2cpp-targets.cmake` with `DN2CPP_RUNTIME_EXPORT`.
Both generated link commands included `-latomic`. The two ELF files were
identical and require `libatomic.so.1` in the target environment. Both ran
under QEMU and matched the control byte for byte. The local DLL has a
different hash from the [frozen cloud input](https://github.com/YingFengTingYu/WindAOT/blob/5334c1d49b20c4cb7f0c664d293a116ad66fba5c/evaluation/LinuxBclRegression/failure-riscv64-BclAbi.json).
The failure at `f002ff30` remains recorded separately.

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
