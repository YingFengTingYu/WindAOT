#!/usr/bin/env bash
# Linux only. Pass cross compiler flags as separate arguments after the output.
set -euo pipefail
root=$(cd "$(dirname "$0")/../.." && pwd)
out=${1:?output executable}
shift
cc=${CC:-cc}
flags=(-O2 -std=gnu11 -pthread -DGC_THREADS -DGC_BUILTIN_ATOMIC -DNO_EXECUTE_PERMISSION)
case "${GC_BACKEND:-unity}" in
    unity)
        gc="$root/third_party/bdwgc"
        flags+=(-DTHREAD_LOCAL_ALLOC -DUSE_SPIN_LOCK -DUSE_COMPILER_TLS)
        ;;
    upstream)
        gc="$root/third_party/bdwgc-upstream"
        flags+=(-DMANUAL_VDB)
        ;;
    *) echo "GC_BACKEND must be unity or upstream" >&2; exit 2 ;;
esac
asm=()
macros=$("$cc" "$@" -dM -E -x c /dev/null)
if grep -Eq '^#define (__sparc__|__sparc|sparc) ' <<<"$macros"; then
    asm=("$gc/sparc_mach_dep.S")
fi
"$cc" "$@" "${flags[@]}" -I"$gc/include" "$gc/extra/gc.c" "${asm[@]}" \
    "$root/evaluation/UnityGCArchitecture/probe.c" -ldl -pthread -o "$out"
