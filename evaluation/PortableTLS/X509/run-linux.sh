#!/usr/bin/env bash
# Requires a current WindAOT tool and installed .NET SDK/runtime; no restore.
# The fixture uses the OpenSSL CLI only to generate an independent public
# certificate/signature, not as a dependency of the generated native program.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to .NET 11 executable}"
: "${WINDAOT_DLL:?Set WINDAOT_DLL to a tool built from the current revision}"
sdk="$(dirname "$(realpath "$DOTNET")")"
test ! -e "$work"; mkdir -p "$work/managed"
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_NOLOGO=1
umask 077
trap 'rm -f -- "$work/key.pem"' EXIT
printf 'WindAOT certificate public key test' > "$work/message"
openssl req -x509 -newkey rsa:2048 -nodes -keyout "$work/key.pem" -out "$work/cert.pem" -subj '/CN=WindAOT Portable Test' -set_serial 0x12345678 -days 2 -sha256 -addext 'basicConstraints=critical,CA:FALSE' -addext 'keyUsage=critical,digitalSignature'
openssl x509 -in "$work/cert.pem" -outform DER -out "$work/cert.der"
openssl dgst -sha256 -sign "$work/key.pem" -out "$work/signature" "$work/message"
rm -f -- "$work/key.pem"
# Use pinned SDK/reference packs without invoking distribution restore.
refs=()
for f in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/*.dll; do refs+=("-r:$f"); done
"$DOTNET" exec "$sdk/sdk/11.0.101/Roslyn/bincore/csc.dll" -noconfig -nostdlib -target:exe -optimize+ -deterministic+ -out:"$work/managed/X509Probe.dll" "${refs[@]}" "$here/Program.cs"
printf '%s\n' '{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}' > "$work/managed/X509Probe.runtimeconfig.json"
args=("$work/cert.der" "$work/message" "$work/signature" "$work/cert.pem")
"$DOTNET" "$work/managed/X509Probe.dll" "${args[@]}"
"$DOTNET" "$WINDAOT_DLL" "$work/managed/X509Probe.dll" -o "$work/project" --platform linux --target x64 --crypto-backend portable --invariant-globalization true --jobs 2
cmake -S "$work/project" -B "$work/PORTABLE" -G Ninja -DCMAKE_BUILD_TYPE=Release -DDN2CPP_USE_CURL=OFF -DDN2CPP_CRYPTO_BACKEND=PORTABLE
cmake --build "$work/PORTABLE" --target app --parallel "${JOBS:-2}"
portable="$work/PORTABLE/bin/X509Probe"
readelf -d "$portable" > "$work/needed.txt"
! grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/needed.txt"
"$portable" "${args[@]}"

# The probe asserts each positive condition. These two negative inputs must fail
# without being accepted as valid certificates/signatures. No core dumps.
ulimit -c 0
printf '\x30\x02\x00\x00' > "$work/bad.der"
python3 - "$work/signature" "$work/bad.sig" <<'PY2'
from pathlib import Path
import sys
sig = bytearray(Path(sys.argv[1]).read_bytes())
sig[0] ^= 1
Path(sys.argv[2]).write_bytes(sig)
PY2
if "$portable" "$work/bad.der" "${args[@]:1}" > "$work/bad-der.log" 2>&1; then
    echo 'FAIL: malformed DER accepted' >&2; exit 1
fi
grep -q 'CryptographicException' "$work/bad-der.log"
if "$portable" "$work/cert.der" "$work/message" "$work/bad.sig" "$work/cert.pem" > "$work/bad-signature.log" 2>&1; then
    echo 'FAIL: corrupt signature accepted' >&2; exit 1
fi
grep -q 'System.Exception: certificate public key verification' "$work/bad-signature.log"
! grep -q '^PASS certificate public key verification$' "$work/bad-signature.log"
echo 'PASS malformed DER and corrupted signature rejection'
