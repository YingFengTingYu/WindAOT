#!/bin/bash
set -e
b="$(cd "$(dirname "$0")" && pwd)"
s="$b/x86_64-conda-linux-gnu/sysroot"; k="$b/cxx-kit"; i="$k/x86_64-conda-linux-gnu/include/c++/11.2.0"
case "$0" in *cxx) c=g++; hdr=(-nostdinc++ -isystem "$i" -isystem "$i/x86_64-conda-linux-gnu"); libs=(-lstdc++);; *) c=gcc; hdr=(); libs=();; esac
for a in "$@"; do case "$a" in -c|-E|-S|-M|-MM|--version|-dump*|-print*) exec "$c" --sysroot="$s" "${hdr[@]}" "$@";; -shared) exec "$c" --sysroot="$s" "${hdr[@]}" -nostdlib "$s/usr/lib64/crti.o" "$("$c" -print-file-name=crtbeginS.o)" "$@" -L"$k/lib" -L"$s/usr/lib64" -L"$s/lib64" "${libs[@]}" -lgcc_s -lc -lm -lpthread -lrt -ldl "$("$c" -print-file-name=crtendS.o)" "$s/usr/lib64/crtn.o";; esac; done
exec "$c" --sysroot="$s" "${hdr[@]}" -no-pie -nostdlib -Wl,--dynamic-linker=/lib64/ld-linux-x86-64.so.2 -Wl,--disable-new-dtags -Wl,-rpath-link,"$k/lib:$s/lib64" "$s/usr/lib64/crt1.o" "$s/usr/lib64/crti.o" "$("$c" -print-file-name=crtbegin.o)" "$@" -L"$k/lib" -L"$s/usr/lib64" -L"$s/lib64" "${libs[@]}" -lgcc_s -lc -lm -lpthread -lrt -ldl "$("$c" -print-file-name=crtend.o)" "$s/usr/lib64/crtn.o"
