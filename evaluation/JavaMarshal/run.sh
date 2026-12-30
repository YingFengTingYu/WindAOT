#!/usr/bin/env bash
# Targeted host test. Keep output outside the repository.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
root=$(cd "$here/../.." && pwd)
core=$root/runtime/core
out=${1:?provide a fresh output directory}
mkdir "$out"
out=$(cd "$out" && pwd)
export TMPDIR=$out

for variant in unity upstream; do
    if [[ $variant == unity ]]; then
        gc=$root/third_party/bdwgc
        options=(-DTHREAD_LOCAL_ALLOC -DUSE_SPIN_LOCK)
    else
        gc=$root/third_party/bdwgc-upstream
        options=(-DMANUAL_VDB)
    fi
    common=(-O1 -DGC_THREADS -I"$gc/include" "${options[@]}")
    "${CC:-cc}" "${common[@]}" -DGC_BUILTIN_ATOMIC -DNO_EXECUTE_PERMISSION \
        -c "$gc/extra/gc.c" -o "$out/$variant.gc.o"
    "${CXX:-c++}" "${common[@]}" -std=c++11 -fno-strict-aliasing \
        -DDN2CPP_AOT_ONLY -DDN2CPP_USE_BOEHM_GC -DDN2CPP_JAVA_MARSHAL \
        -DDN2CPP_INVARIANT_GLOBALIZATION -DDN2CPP_PREDEFINED_CULTURES_ONLY \
        -ffunction-sections -fdata-sections -Wl,--gc-sections \
        -I"$core" -I"$root/third_party" "$here/probe.cpp" \
        "$core"/dn2cpp_{gc,java_marshal,exceptions,tasks,runtime,typeinfo,metadata,casts}.cpp \
        "$core"/intrinsics/dn2cpp_{format,string_core,system_globalization,system_reflection,system_array,system_string}.cpp \
        "$core/platform/posix/dn2cpp_pal_posix.cpp" "$out/$variant.gc.o" \
        -ldl -pthread -o "$out/$variant"
    for incremental in 0 1; do
        echo "$variant incremental=$incremental"
        DN2CPP_GC_INCREMENTAL=$incremental timeout 20s "$out/$variant"
    done
done
