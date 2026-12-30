#!/usr/bin/env bash
# Compare original BCL IL compiled by WindAOT/Mbed TLS against CoreCLR.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to a matching .NET 11 executable}"
: "${WINDAOT_DLL:?Set WINDAOT_DLL to the built WindAOT tool DLL}"
test ! -e "$work"; mkdir -p "$work"
"$DOTNET" build "$here/AesProbe.csproj" -c Release -p:NuGetAudit=false -o "$work/managed" --artifacts-path "$work/obj"
for mode in classic gcm ccm chacha kw; do
    "$DOTNET" "$work/managed/AesProbe.dll" "$mode" > "$work/reference-$mode.txt"
done
"$DOTNET" "$WINDAOT_DLL" "$work/managed/AesProbe.dll" -o "$work/project" --platform linux --target x64 --crypto-backend portable --invariant-globalization true --jobs 2
cmake -S "$work/project" -B "$work/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_USE_CURL=OFF
cmake --build "$work/build" --target app --parallel "${JOBS:-2}"
exe="$work/build/bin/AesProbe"
readelf -d "$exe" > "$work/needed.txt"
if grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/needed.txt"; then
    echo 'Unexpected startup OpenSSL dependency' >&2; exit 1
fi
"$exe"
for mode in classic gcm ccm chacha kw; do
    "$exe" "$mode" > "$work/portable-$mode.txt"
    diff -u "$work/reference-$mode.txt" "$work/portable-$mode.txt"
    echo "$mode cross-provider PASS"
done
"$exe" ccm-guard
native="$work/project/native"
"${CXX:-c++}" -std=c++11 -Wall -Wextra -Werror -DDN2CPP_CRYPTO_BACKEND_PORTABLE=1 \
    -I "$native/third_party/mbedtls/include" \
    "$here/native.cpp" "$native/runtime/core/intrinsics/dn2cpp_portable_aes.cpp" \
    "$work/build/native/runtime/libdn2cpp_mbedtls.a" -o "$work/native"
"$work/native"
