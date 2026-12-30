#!/usr/bin/env bash
# Loopback-only test: TLS trust, hostname validation and no silent downgrade.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to .NET 11 executable}"
: "${WINDAOT_DLL:?Set WINDAOT_DLL to built WindAOT tool DLL}"
test ! -e "$work"; mkdir -p "$work"
"$DOTNET" build "$here/HttpProbe.csproj" -c Release -p:PublishAot=false -p:NuGetAudit=false -o "$work/managed" --artifacts-path "$work/obj"
for backend in portable disabled; do
    "$DOTNET" "$WINDAOT_DLL" "$work/managed/HttpProbe.dll" -o "$work/$backend-project" --platform linux --target x64 --crypto-backend "$backend" --invariant-globalization true --jobs 2
    cmake -S "$work/$backend-project" -B "$work/$backend" -G Ninja -DCMAKE_BUILD_TYPE=Release
    cmake --build "$work/$backend" --target app --parallel "${JOBS:-3}"
    exe="$work/$backend/bin/HttpProbe"
    readelf -d "$exe" > "$work/$backend/needed.txt"
    if grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/$backend/needed.txt"; then
        echo 'Unexpected startup TLS dependency' >&2; exit 1
    fi
    "$exe"
done
fixture="$work/fixture"; mkdir "$fixture"; cp "$here/server.py" "$fixture/"
(
 cd "$fixture"
 openssl req -x509 -newkey rsa:2048 -sha256 -days 1 -nodes -subj /CN=WindAOT-test-CA -keyout ca.key -out ca.crt >/dev/null 2>&1
 openssl req -newkey rsa:2048 -nodes -subj /CN=localhost -keyout server.key -out server.csr >/dev/null 2>&1
 printf 'subjectAltName=DNS:localhost\nextendedKeyUsage=serverAuth\n' > server.ext
 openssl x509 -req -in server.csr -CA ca.crt -CAkey ca.key -CAcreateserial -out server.crt -days 1 -sha256 -extfile server.ext >/dev/null 2>&1
 openssl verify -CAfile ca.crt server.crt
)
python3 "$fixture/server.py" > "$fixture/server.log" 2>&1 &
pid=$!; trap 'kill "$pid" 2>/dev/null || true; wait "$pid" 2>/dev/null || true' EXIT
for n in $(seq 1 50); do test -s "$fixture/ports" && break; sleep .2; done
read -r http tls < "$fixture/ports" || true
test -n "$http" && test -n "$tls"
export NO_PROXY=localhost,127.0.0.1 no_proxy=localhost,127.0.0.1
export DN2CPP_HTTP_CAINFO="$fixture/ca.crt"
portable="$work/portable/bin/HttpProbe"; disabled="$work/disabled/bin/HttpProbe"
url="https://localhost:$tls/"; bad="https://127.0.0.1:$tls/"; plain="http://127.0.0.1:$http/"; redirect="${plain}redirect"
for a in "$url" "$plain" "$redirect"; do timeout 25 "$portable" "$a"; done
timeout 25 "$portable" "$bad" reject
env -u DN2CPP_HTTP_CAINFO timeout 25 "$portable" "$url" reject
timeout 25 "$disabled" "$plain"
for a in "$url" "$redirect"; do timeout 25 "$disabled" "$a" reject; done
