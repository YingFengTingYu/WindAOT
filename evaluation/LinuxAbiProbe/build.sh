#!/usr/bin/env bash
set -euo pipefail
out=${1:?output executable}
shift
root=$(cd "$(dirname "$0")/../.." && pwd)
core="$root/runtime/core"
posix="$core/platform/posix"
"${CXX:-c++}" "$@" -std=c++11 -O1 -pthread -D_FILE_OFFSET_BITS=64 -D_TIME_BITS=64 \
    -ffunction-sections -fdata-sections -I"$core" -I"$core/.." -I"$root/third_party/bdwgc/include" \
    "$root/evaluation/LinuxAbiProbe/probe.cpp" "$posix/dn2cpp_system_native.cpp" \
    "$posix/dn2cpp_posix_files.cpp" "$posix/dn2cpp_socket_unix.cpp" \
    "$posix/dn2cpp_socket_address_unix.cpp" "$posix/dn2cpp_socket_events_unix.cpp" \
    -Wl,--gc-sections -o "$out"
