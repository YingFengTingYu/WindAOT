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
