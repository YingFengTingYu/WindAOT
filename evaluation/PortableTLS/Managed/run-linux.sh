#!/usr/bin/env bash
# Real managed IL -> WindAOT -> C++11 -> native Linux executable.
# Usage: DOTNET=... WINDAOT_DLL=... ./run-linux.sh /absolute/fresh/work
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to .NET 11 executable}"
: "${WINDAOT_DLL:?Set WINDAOT_DLL to built WindAOT tool DLL}"
sdk="$(dirname "$(realpath "$DOTNET")")"
framework="$sdk/shared/Microsoft.NETCore.App/11.0.1"
pal="$framework/libSystem.Security.Cryptography.Native.OpenSsl.so"
test -f "$pal"; test ! -e "$work"; mkdir -p "$work"
"$DOTNET" build "$here/PolicyProbe.csproj" -c Release -o "$work/managed" --artifacts-path "$work/obj" -p:NuGetAudit=false
for cmd in hash rsa rng; do "$DOTNET" "$work/managed/PolicyProbe.dll" "$cmd"; done
for backend in PORTABLE DISABLED OPENSSL; do
    "$DOTNET" "$WINDAOT_DLL" "$work/managed/PolicyProbe.dll" -o "$work/$backend-project" --platform linux --target x64 --crypto-backend "$backend" --invariant-globalization true --jobs 2
    cmake -S "$work/$backend-project" -B "$work/$backend" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_USE_CURL=OFF -DDN2CPP_CRYPTO_BACKEND="$backend"
    cmake --build "$work/$backend" --target app --parallel "${JOBS:-3}"
    readelf -d "$work/$backend/bin/PolicyProbe" > "$work/$backend/needed.txt"
    if grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/$backend/needed.txt"; then
        echo "Unexpected mandatory crypto library in $backend" >&2; exit 1
    fi
    "$work/$backend/bin/PolicyProbe"
done
portable="$work/PORTABLE/bin/PolicyProbe"
"$portable" hash
"$portable" rng
"$portable" rsa
for cmd in hash rng rsa; do "$work/DISABLED/bin/PolicyProbe" "$cmd" unavailable; done
openssl="$work/OPENSSL/bin/PolicyProbe"
# No PAL in the app directory: ordinary startup works, crypto fails on use.
for cmd in hash rng rsa; do "$openssl" "$cmd" unavailable; done
# The dynamic linker search path cannot supply a PAL. Even a loadable
# app-local copy with trailing bytes must fail the selected pack's digest.
LD_LIBRARY_PATH="$framework:${LD_LIBRARY_PATH:-}" "$openssl" hash unavailable
cp "$pal" "$work/OPENSSL/bin/"
printf 'different-build' >> "$work/OPENSSL/bin/${pal##*/}"
"$openssl" hash unavailable
cp "$pal" "$work/OPENSSL/bin/"
for cmd in hash rng rsa; do "$openssl" "$cmd"; done
# Deterministic missing-libssl fault in this disposable test process only.
# This does not modify or remove the host crypto libraries.
cat > "$work/no_ssl.c" <<'C'
#define _GNU_SOURCE
#include <dlfcn.h>
#include <string.h>
void* dlopen(const char* name, int flags) {
    void* (*real_dlopen)(const char*,int) = dlsym(RTLD_NEXT,"dlopen");
    if (name && (strstr(name,"libssl.so") || strstr(name,"libcrypto.so"))) return 0;
    return real_dlopen(name,flags);
}
C
cc -fPIC -shared "$work/no_ssl.c" -ldl -o "$work/no_ssl.so"
LD_PRELOAD="$work/no_ssl.so" "$openssl"
for cmd in hash rng rsa; do LD_PRELOAD="$work/no_ssl.so" "$openssl" "$cmd" unavailable; done
