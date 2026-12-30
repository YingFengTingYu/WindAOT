# Linux ABI probe

Build a small ELF with the Linux target's C++11 headers and the actual file,
clock, signal, socket and epoll PAL entry points. Linker section GC omits
unrelated runtime functions. No application export or managed runtime is required.

Run these commands from the repository root on a Linux development host.

```bash
set -eu
out=$(mktemp -d)
build=evaluation/LinuxAbiProbe/build.sh
bash "$build" "$out/native"
"$out/native"
```

For QEMU user mode, select a target compiler and matching glibc root.
The build script forwards extra arguments such as `--sysroot` to the compiler.
Use separate executables for each target.

```bash
CXX=sparc64-linux-gnu-g++ bash "$build" "$out/sparc64"
qemu-sparc64 -cpu 'TI UltraSparc II' -L "$SPARC_ROOT" "$out/sparc64"
CXX=loongarch64-linux-gnu-g++ bash "$build" "$out/loongarch64"
qemu-loongarch64 -cpu la464 -L "$LOONG_ROOT" "$out/loongarch64"
```

Use an explicit executable path on a local filesystem with advisory read locks
and large-file support. The probe opens itself read-only, seeks and takes a
shared lock past 8 GiB without growing the file. It also checks a private
file mapping, anonymous memory, monotonic time, signal and errno translations,
unaligned IPv6 addresses, timeout conversion, vectored writes and delivery of
two epoll events on an unnamed Unix socket pair. No external connection or
listening socket is used.

Output values for fields are `offset:size` in bytes. Differences across
architectures are expected. For instance, SPARC64 glibc has a 4-byte
`timeval.tv_usec` and different `SO_RCVTIMEO` and `SOL_SOCKET` values.
The test compares the PAL behavior with the target's native APIs, including
the kernel's timeout rounding, and exits nonzero on a mismatch. It assumes
64-bit file offsets and time. Full managed P/Invoke lowering, SDK-provided
libraries and actual target kernels require their own validation.

On 32-bit Linux a failing timeout check can indicate an emulator issue.
Check both SO_RCVTIMEO and SO_SNDTIMEO with a native C socket pair under
the same libc. For time64 the returned length should be 16 bytes. The same
seven ILP32 probes failed under QEMU user mode 8.2.2, 10.0.13 and 11.1.4
and passed under the [upstream development snapshot](https://github.com/qemu/qemu/blob/a8576ec53c3204c6335270e7b71270da272bf56a/linux-user/syscall.c#L2661-L2695).
The x86 executable also passed on the host kernel without emulation. See
the [architecture matrix](../../docs/LINUX-ARCHITECTURE-MATRIX.md).
