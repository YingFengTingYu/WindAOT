#!/usr/bin/env bash
# Evaluation-only local trust path/guard checks, no actual user store reads.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
test ! -e "$work"; mkdir -p "$work/fixtures"; cd "$work"
g++ -std=c++11 -O2 -Wall -Wextra -Werror -Wframe-larger-than=4096 "$here/store-guard.cpp" "$here/store-guard-probe.cpp" -o store-guard-probe
d="$work/fixtures"
mkdir "$d/empty" "$d/nonpfx" "$d/mixed-pfx" "$d/pfx-link" "$d/pfx-dir" "$d/pfx-dir/test.pfx" "$d/bad-pfx-link" "$d/only-dir" "$d/only-dir/child" "$d/disallowed" "$d/disallowed-link" "$d/unreadable"
printf 'irrelevant noncertificate\n' > "$d/nonpfx/notes.txt"
printf 'dummy PFX marker, not secret or certificate\n' > "$d/mixed-pfx/data.PfX"
chmod 000 "$d/mixed-pfx/data.PfX"
ln -s ../mixed-pfx/data.PfX "$d/pfx-link/file.pfx"
ln -s ../missing "$d/bad-pfx-link/missing.pfx"
printf 'not a directory\n' > "$d/file"
ln -s missing "$d/dangling"
printf 'test Disallowed marker\n' > "$d/disallowed/entry"
ln -s ../empty "$d/disallowed-link/link"
chmod 000 "$d/unreadable"
trap 'chmod 700 "$d/unreadable"; chmod 600 "$d/mixed-pfx/data.PfX"' EXIT
./store-guard-probe "$d" | tee store-guard.log
readelf -d store-guard-probe > needed.txt
