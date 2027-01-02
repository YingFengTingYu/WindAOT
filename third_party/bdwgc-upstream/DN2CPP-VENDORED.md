# Vendored Boehm-Demers-Weiser GC (upstream, dev-only alternate backend)

This tree is the **pre-fork upstream bdw-gc snapshot**, kept as a
development-only alternate GC backend. The production backend is the Unity
fork in `third_party/bdwgc/` (see its `DN2CPP-VENDORED.md`); this tree is
included alongside the Unity fork in the CLI's native source package.
Select `-DDN2CPP_GC_BACKEND=upstream` in the runtime or generated CMake
project for behavioral comparisons. watchOS and Windows 8.x packages
require the Unity fork's thread suspension support. An imported runtime
must match the requested collector.

## Version

- **bdw-gc 8.2.8** (`include/gc_version.h`: 8.2.8).
- Upstream: https://github.com/bdwgc/bdwgc — release tarball
  `https://github.com/bdwgc/bdwgc/releases/download/v8.2.8/gc-8.2.8.tar.gz`.

## Local modifications

- `mark.c` and `include/gc_mark.h` expose the Unity empty mark stack callback
  used by WindAOT for DependentHandle tracing. Both serial and parallel
  marking return to the ordinary marker when the callback adds work.

- `include/private/gc_atomic_ops.h` adds a `#if defined(_MSC_VER) &&
  !defined(__clang__)` arm implementing the `GC_BUILTIN_ATOMIC` subset with
  `_Interlocked*` intrinsics: real MSVC (`cl.exe`) has no `__atomic_*` /
  `__GCC_ATOMIC_*` builtins, which the GNU/Clang arm below it relies on.
  The adapter follows the bundled Unity fork's WindAOT changes, using
  32-bit operations on Win32 and 64-bit operations on Win64 so that a
  read-modify-write touches exactly one collector word.
- `include/private/gcconfig.h` falls back to `__SIZEOF_POINTER__` for
  LoongArch compilers that do not supply `_LOONGARCH_SZPTR`.
- Android RISC-V uses the existing Bionic data segment discovery in
  `os_dep.c` and declares the `_end` fallback for Android Clang in
  `include/private/gcconfig.h`. Linux RISC-V keeps its original symbols.
- Linux SPARC builds also compile
  [`sparc_mach_dep.S` from 8.2.8](https://github.com/bdwgc/bdwgc/blob/v8.2.8/sparc_mach_dep.S)
  to flush register windows and clear stack slots. The LF-normalized source SHA-256 is
  `257ed198c4d1cb92e5025a62882aff971c3955672b2877beda10a010b034f75b`.
  Local changes add attribution and a Linux non-executable stack note and
  normalize indentation. The assembly instructions are unchanged.

## How it is built

The collector is built as a **single-file amalgamation**: `extra/gc.c` `#include`s
every root `*.c`. The runtime's `#include <gc.h>` resolves against `include/`
(added as `-Ithird_party/bdwgc-upstream/include`).

Confirmed compile flags (Apple clang, macOS arm64; also intended for Linux):

```sh
clang -c -x c -std=c11 -O2 -fPIC -w \
    -DGC_THREADS -DGC_BUILTIN_ATOMIC -DNO_EXECUTE_PERMISSION \
    -Ithird_party/bdwgc-upstream/include third_party/bdwgc-upstream/extra/gc.c -o bdwgc.o
```

- **`-DGC_THREADS`** — thread-aware build (ahead of managed-thread support; the
  runtime currently runs single-threaded, which a thread-aware GC handles fine).
- **`-DGC_BUILTIN_ATOMIC`** — use the compiler's `__atomic_*` builtins (or the
  MSVC arm above) instead of libatomic_ops, so **libatomic_ops is not vendored**.
- **`-DNO_EXECUTE_PERMISSION`** — do not request executable heap pages.
- **No `THREAD_LOCAL_ALLOC`**, unlike the production fork. Where the client
  records changed pages itself, as in the runtime's incremental mode, this
  release refills a per-thread list with a single object, so each allocation
  would pay for the list and for the locked allocator. It also keeps a thread's
  key after the thread has unregistered, which the fork's local changes prevent.
- **`-w`** — third-party source; on macOS 13+ it warns about the deprecated
  `get_etext`/`get_end` (used for the data-segment bounds) — harmless, suppressed.

> Linker note (macOS, thread-aware build): linking the object emits a few
> `REFERENCED_DYNAMICALLY flag on symbol '_catch_exception_raise*' is deprecated`
> warnings. These are the Mach exception handlers used to stop threads for a
> collection — required for `GC_THREADS` on Darwin, harmless.

## What was kept / dropped

Kept: every root `*.c` (all are pulled in by `extra/gc.c`), `extra/gc.c`,
`sparc_mach_dep.S`, the
whole `include/` tree (public + `private/` headers), and `README.md` /
`README.QUICK` / `AUTHORS` / `ChangeLog` for the license/attribution notices
(the permissive bdw-gc license is also retained in every source-file header).

Dropped (not needed for the amalgamation): the autotools/CMake build system,
`tests/`, `doc/`, the `cord/` string library, the C++ allocator variants
(`gc_cpp.*`, `gc_badalc.*`), other `extra/` platform stubs, and
`ia64_save_regs_in_stack.s`.

## License

The upstream permissive license is transcribed in [`LICENSE`](LICENSE) (a
verbatim copy of the "Copyright & Warranty" section of the upstream
`README.md`). Individual source notices are retained.

## Updating to a new bdw-gc version

1. Download the new release tarball and replace this tree with the same subset
   (root `*.c`, `extra/gc.c`, `sparc_mach_dep.S`, `include/`, the license/attribution files).
2. Reapply the MSVC atomics, LoongArch, Android RISC-V and SPARC modifications above if still needed.
3. Update the version and confirmed flags if upstream changes them.
