#!/usr/bin/env bash
# Real .NET IL -> WindAOT -> C++11 and cross-provider RSA interoperability.
# Run with a tool built from the corresponding source revision. Scratch work
# and ephemeral test private keys stay in the supplied new work directory.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to the .NET 11 executable}"
: "${WINDAOT_DLL:?Set WINDAOT_DLL to WindAOT built from this revision}"
test ! -e "$work"; mkdir -p "$work"
"$DOTNET" build "$here/PublicKeyProbe.csproj" -c Release -o "$work/managed" --artifacts-path "$work/obj" -p:NuGetAudit=false
"$DOTNET" "$work/managed/PublicKeyProbe.dll"
"$DOTNET" "$WINDAOT_DLL" "$work/managed/PublicKeyProbe.dll" -o "$work/project" --platform linux --target x64 --crypto-backend portable --invariant-globalization true --jobs 2
cmake -S "$work/project" -B "$work/PORTABLE" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_USE_CURL=OFF -DDN2CPP_CRYPTO_BACKEND=PORTABLE
cmake --build "$work/PORTABLE" --target app --parallel "${JOBS:-3}"
portable="$work/PORTABLE/bin/PublicKeyProbe"
readelf -d "$portable" > "$work/needed.txt"
if grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/needed.txt"; then
    echo "Unexpected mandatory SSL library" >&2; exit 1
fi
"$portable"
# Native key format/signature/ciphertext interoperability in both directions.
umask 077
mkdir "$work/from-coreclr" "$work/from-portable"
trap 'rm -f -- "$work/from-coreclr/key.p8" "$work/from-portable/key.p8"' EXIT
"$DOTNET" "$work/managed/PublicKeyProbe.dll" make "$work/from-coreclr"
"$portable" consume "$work/from-coreclr"
"$portable" make "$work/from-portable"
"$DOTNET" "$work/managed/PublicKeyProbe.dll" consume "$work/from-portable"
