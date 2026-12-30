#!/usr/bin/env bash
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
out=${1:?output executable}
shift
cc=${CC:-cc}
gc="$root/third_party/bdwgc"
flags=(-O2 -std=gnu11 -pthread -DGC_THREADS -DGC_BUILTIN_ATOMIC -DNO_EXECUTE_PERMISSION -DTHREAD_LOCAL_ALLOC -DUSE_SPIN_LOCK -DUSE_COMPILER_TLS "-I$gc/include")
asm=()
if "$cc" "$@" -dM -E -x c /dev/null | grep -E '^#define (__sparc__|__sparc) ' >/dev/null; then
    asm=("$gc/sparc_mach_dep.S")
fi
"$cc" "$@" "${flags[@]}" "$gc/extra/gc.c" "${asm[@]}" "$root/evaluation/UnityGCArchitecture/probe.c" -ldl -pthread -o "$out"
