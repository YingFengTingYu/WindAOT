#!/usr/bin/env bash
# Run a local ELF binary or supply a user-mode emulator and its arguments.
set -euo pipefail
bin=$(realpath "${1:?probe executable}")
shift
export LC_ALL=C
runs=${RUNS:-1}
[[ $runs =~ ^[1-9][0-9]*$ ]] || { echo 'RUNS must be a positive integer' >&2; exit 2; }
elf=$("${READELF:-readelf}" -W -h -l "$bin")
awk '/Class:|Data:|Machine:/ {print}
     $1=="GNU_STACK" {print; ++count; if ($(NF-1)!="RW") bad=1}
     END {if (count!=1 || bad) {print "Expected one RW GNU_STACK" > "/dev/stderr"; exit 1}}' <<<"$elf"
for mode in stw incremental; do
    for ((i=0; i<runs; i++)); do
        line=$(timeout "${PROBE_TIMEOUT:-60s}" "$@" "$bin" "$mode")
        echo "$line"
        grep -Eq "^PASS pointer=[48] mode=$mode threads=4 roots=ok finalization=ok weak=ok " <<<"$line"
    done
done
