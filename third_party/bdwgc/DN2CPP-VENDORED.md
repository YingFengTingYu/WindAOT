# Vendored Boehm-Demers-Weiser GC (Unity fork)

This directory is a vendored subset of Unity Technologies' bdwgc fork. The
collector is compiled directly into the dn2cpp runtime.

## Version

- Repository: https://github.com/Unity-Technologies/bdwgc
- Branch: `unity-master`
- Commit: `4314cf4a2b1473ae8ec1aac7887af91d0fbe4d0c`
- Collector version: 7.7.0 development (`include/gc_version.h`)

`third_party/bdwgc-upstream/` holds the pre-fork upstream bdw-gc 8.2.8
snapshot as a development-only alternate backend, selected with
`-DDN2CPP_GC_BACKEND=upstream`; see its own `DN2CPP-VENDORED.md`.

## Local modifications

- On watchOS only, `GC_WIND_WATCHOS` selects the existing pthread
  signal protocol and Darwin stack bounds. The watchOS SDK excludes
  Mach thread suspend/resume and register access. Darwin also lacks
  unnamed POSIX semaphores, so this port uses lock-free acknowledgements
  from signal handlers and the existing lost-signal retry loop. Both
  collection modes keep the same write barriers and stack scanning.
  The runtime reserves SIGUSR1/SIGUSR2. Managed execution must use
  regular threads, as Darwin workqueue threads reject pthread_kill.
  The SwiftUI host creates a dedicated Foundation Thread for Main.

- `include/gc_tiny_fl.h` defaults to 96 thread-local size classes when
  WindAOT enables `DN2CPP_GC_MEDIUM_LISTS` on Windows desktop x64 with
  16-byte granules and normal heap blocks. Each thread keeps an extra
  1,136 bytes of list heads and can retain additional free objects.
  An explicit `GC_TINY_FREELISTS` setting still takes precedence.
  `include/private/gc_priv.h` checks that the lists fit the small-object
  size map. Other platforms and the upstream collector keep their defaults.

- `mark.c` also invokes the existing empty mark stack callback after parallel
  marking and respects mark stack invalidation in that callback. This lets
  DependentHandle processing submit another round of ordinary tracing.

- `include/private/gc_atomic_ops.h` implements the `GC_BUILTIN_ATOMIC` subset
  with `_Interlocked*` intrinsics under real MSVC. Unity's GNU/Clang arm uses
  `__atomic_*`, which `cl.exe` does not provide.
- The GNU/Clang test-and-set adapter in that header follows BDWGC 8.2.8.
  It converts the builtin's boolean return to `AO_TS_SET` or `AO_TS_CLEAR`.
  GCC on SPARC stores 255 in the lock byte but returns 1 for a held lock.
  Without normalization, the contended path can treat a held lock as free.
- `include/private/gcconfig.h` adapts Linux LoongArch detection, pointer
  alignment and data start from BDWGC 8.2.8. It uses the fork's explicit
  Linux stack and dynamic loading settings. The compiler can supply the
  pointer width in bits or its size in bytes.
- The same header follows BDWGC 8.2.8 in excluding `_WIN32` from the
  bare-metal AArch64 branch. Clang targeting Windows ARM64 defines both
  `__aarch64__` and `_WIN32`. The Win32 stack discovery code must own
  that target without a reference to the bare-metal `__stack_base__`.
- Android RISC-V uses the existing Bionic data segment discovery in
  `os_dep.c` and declares the `_end` fallback for Android Clang in
  `include/private/gcconfig.h`. The `misc.c` guard from BDWGC 8.2.8 avoids a
  fault-based search when `dl_iterate_phdr` already covers the main image.
  Linux RISC-V keeps its original symbols.
- Linux SPARC builds also compile `sparc_mach_dep.S` from
  [BDWGC 8.2.8](https://github.com/bdwgc/bdwgc/blob/v8.2.8/sparc_mach_dep.S)
  for register-window flushing and stack clearing. The LF-normalized source SHA-256 is
  `257ed198c4d1cb92e5025a62882aff971c3955672b2877beda10a010b034f75b`.
  Both vendored copies carry the same local attribution, indentation changes
  and Linux non-executable stack note.
- `mark_rts.c` provides `GC_remove_roots` on Windows. dn2cpp unregisters
  malloc-backed finalizer spill roots before freeing them, while Unity's fork
  omits that API implementation on Windows.
- `include/private/gcconfig.h` keeps Emscripten stack scanning enabled and marks
  its direction; `os_dep.c` obtains its cold end from
  `emscripten_stack_get_base()`. The runtime link runs Binaryen's SpillPointers
  pass, making pointer locals visible in the linear-memory stack; Unity's
  `STACK_NOT_SCANNED` setting would leave those roots unmarked.
- `thread_local_alloc.c` takes an object from a nonempty per-thread list before
  any other work, and counts the bytes a thread requests in the record that
  holds its lists (`GC_get_thread_requested_bytes` in `gc.h`). The fast
  path checks the byte limit of the largest list before rounding, including
  the optional extra byte for interior pointers. This avoids a saturating
  addition on normal requests. Larger requests still use the original
  slow path, including its overflow handling.
- `thread_local_alloc.c` records the page of a new object as changed. Collections
  mark the free objects on the per-thread lists, so a new object may already
  carry a mark, and the next partial collection would not look at what was
  stored in it first.
- `include/private/thread_local_alloc.h` resets the thread's key when it
  unregisters. A host callback may still allocate while the thread exits, and
  the record and its lists are no longer the thread's by then.
- `os_dep.c` tests a dirty bit before setting it. Threads that store into the
  same pages would otherwise contend for the bitmap on every recorded store.
- `dyn_load.c` excludes its `load_segs` table from the roots during `GC_INIT`.
  Unity's code does so in the scan of loaded libraries, which dn2cpp turns off
  on ELF targets, and every collection would then scan the table.

These modifications retain a notice at the source site as required by the
collector's license.

## Build

`extra/gc.c` is the single-file amalgamation compiled by
`runtime/CMakeLists.txt`. Native builds define `GC_THREADS`,
`GC_BUILTIN_ATOMIC`, `NO_EXECUTE_PERMISSION`, `THREAD_LOCAL_ALLOC`, and
`USE_SPIN_LOCK`, and outside Windows `USE_COMPILER_TLS`. Emscripten builds omit
the thread-related four and additionally define `GC_DISABLE_INCREMENTAL` and
`_GNU_SOURCE`.

The Emscripten fork configuration reports an empty static-data range. dn2cpp
registers its `dn2cpp_roots` linker section after `GC_INIT`; stack roots are
covered by the source modification above and the SpillPointers link pass.

## Vendored subset

Kept: every root `*.c`, `extra/gc.c`, `sparc_mach_dep.S` from upstream,
the complete `include/` tree, and
`README.md`, `README.QUICK`, `AUTHORS`, and `ChangeLog`. Unity's amalgamation
requires its root `heapsections.c` and `vector_mlc.c` files.

Dropped: build-system files, tests, documentation outside the root readmes,
the cord implementation, C++ allocator sources, other `extra/` programs, and
other assembly sources not included by `extra/gc.c`.

## License

[`LICENSE`](LICENSE) transcribes the `Copyright & Warranty` section of the
vendored fork's `README.md`. Source files retain their individual notices.

## Updating

Replace the same subset from a pinned Unity fork commit, reapply the local
modifications, update this provenance, and run the regression gates. The gate
cache hashes the contents of the complete vendored third-party tree.
