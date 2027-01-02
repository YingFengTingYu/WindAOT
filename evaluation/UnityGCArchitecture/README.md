# Collector probes

## Native atomic word and incremental marking

Run in both x86 and x64 MSVC developer shells from the repository root.
The probe uses the runtime's CMake collector target. It checks for writes
to an adjacent word, then exercises the incremental dirty bitmap.

```powershell
foreach ($gc in 'unity','upstream') {
    $out = "artifacts/gc-word/$env:VSCMD_ARG_TGT_ARCH-$gc"
    cmake -S evaluation/UnityGCArchitecture -B $out -G Ninja -DCMAKE_BUILD_TYPE=Release "-DDN2CPP_GC_BACKEND=$gc"
    cmake --build $out --target collector_word
    ctest --test-dir $out --output-on-failure
}
```

## Linux threaded collectors

These probes compile the actual vendored C collectors independently of the
managed runtime. Use Bash, a Linux C compiler with C11 atomics, `readelf`,
`realpath` and `timeout`. Run the following from the repository root.

```bash
set -eu
p=evaluation/UnityGCArchitecture
out=$(mktemp -d)
for backend in unity upstream; do
    GC_BACKEND="$backend" bash "$p/build-native.sh" "$out/$backend"
    RUNS=3 bash "$p/check.sh" "$out/$backend"
done
```

For cross builds, set `CC` to the target compiler executable. Append any
compiler or sysroot flags as separate arguments after the output path.
The compiler's predefined macros determine whether to assemble the SPARC
register-window routines. Pass the user-mode emulator, CPU and target root
after the executable when checking a foreign binary. For example, with
a configured cross compiler and `QROOT` containing the target loader and libc:

```bash
CC=sparc64-linux-gnu-gcc bash "$p/build-native.sh" "$out/sparc64"
bash "$p/check.sh" "$out/sparc64" qemu-sparc64 -cpu 'TI UltraSparc II' -L "$QROOT"

# Set QROOT to the LoongArch sysroot for this command pair.
CC=loongarch64-linux-gnu-gcc bash "$p/build-native.sh" "$out/loongarch64"
bash "$p/check.sh" "$out/loongarch64" qemu-loongarch64 -cpu la464 -L "$QROOT"
```

The default collector is Unity. To test the pointer-size fallback with
LoongArch GCC, append `-U_LOONGARCH_SZPTR` to the build command. Use
`READELF` to select another GNU-compatible reader and `PROBE_TIMEOUT` to
override the 60-second limit per run.

`check.sh` prints the ELF class, byte order and machine and requires one
read/write, non-executable GNU stack. It runs STW and incremental in fresh
processes. Each process checks the actual collector mode before and after
the workload. The incremental case also drives an explicit collection
to completion. Both exercise the atomic lock adapter, write barriers,
four registered workers with live interior pointers through at least
twelve collections, finalization and disappearing links. Only Unity
checks per-thread allocation counters. Upstream checks that manual dirty
tracking is enabled. User-mode emulation covers the collector and Linux
user ABI only. A complete application and physical hardware need separate tests.
