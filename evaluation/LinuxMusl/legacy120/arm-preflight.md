# ARM64 and ARMv7 hard-float preflight

Both disposable GCC 12.3 sysroots use the exact pristine upstream musl 1.2.0 source, verified with the same procedure in [pristine-headers.md](pristine-headers.md). Each active non-kernel header set matches all 218 staged musl headers. No extra libc headers. Existing GCC support libraries / Linux UAPI retained intentionally. The standalone C++11 thread, mutex, exception, and time_t control was built after the clean header audit and actually ran under QEMU user mode. Original application tests still building.

| Target | Bootlin archive SHA256 (stable-2024.02-1) | libc.so SHA256 | ELF interpreter | Output |
|---|---|---|---|---|
| AArch64 | `aaa1a5c9212067de3618afbb8f3de4047d99fa1d23e5bc1452bab7fd3744df2e` | `db29b46778e72044fb569383ebea8250d2fc449825c5c2e50a0d013391fcca66` | `/lib/ld-musl-aarch64.so.1` | `ok 1 8` |
| ARMv7 hard-float | `88b5f04190e095969bd4fa5ffb4322181f2311b09e075d6ee13d74e88e7bff32` | `79c46ab029f3ec7ed69f07978ddcca14cf1e90a86d58db7b6920ef6d1e7c8d33` | `/lib/ld-musl-armhf.so.1` | `ok 1 8` |

For both the exact loader self-reports Version 1.2.0; ELF dependencies are libc.so, libstdc++.so.6, and libgcc_s.so.1. In particular `sizeof(time_t)` is eight bytes on ARM32. This is a native control, not the WindAOT managed runtime matrix. ARM32 managed tests will execute in a real Linux guest rather than trusting QEMU user-mode stack discovery.
