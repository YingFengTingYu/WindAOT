#!/usr/bin/env bash
# Local in-memory fixture only; no host trust edits/network.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "${1:?new work directory required}")"
: "${DOTNET:?Set DOTNET to .NET 11.0.101 executable}"
sdk="$(dirname "$(realpath "$DOTNET")")"
test ! -e "$work";mkdir -p "$work"/{fixture,managed,home,xdg,local-data,empty-root}
chmod 700 "$work/xdg";cd "$work";umask 077
trap 'rm -f -- "$work"/fixture/*.key "$work"/fixture/*.csr "$work"/fixture/*.srl "$work"/fixture/*.ext "$work"/fixture/*-key.der' EXIT
openssl req -x509 -newkey rsa:2048 -nodes -keyout fixture/root.key -out fixture/root.pem -subj '/CN=owned TLS test root' -days 2 -sha256 -addext 'basicConstraints=critical,CA:TRUE,pathlen:1' -addext 'keyUsage=critical,keyCertSign,cRLSign' >/dev/null 2>&1
openssl req -new -newkey rsa:2048 -nodes -keyout fixture/inter.key -out fixture/inter.csr -subj '/CN=owned TLS intermediate' >/dev/null 2>&1
printf '%s\n' 'basicConstraints=critical,CA:TRUE,pathlen:0' 'keyUsage=critical,keyCertSign,cRLSign' 'subjectKeyIdentifier=hash' 'authorityKeyIdentifier=keyid,issuer' > fixture/inter.ext
openssl x509 -req -in fixture/inter.csr -CA fixture/root.pem -CAkey fixture/root.key -CAcreateserial -out fixture/inter.pem -days 1 -sha256 -extfile fixture/inter.ext >/dev/null 2>&1
printf '%s\n' 'basicConstraints=critical,CA:FALSE' 'keyUsage=critical,digitalSignature' 'extendedKeyUsage=serverAuth' 'subjectAltName=DNS:portable.example.test' > fixture/leaf.ext
openssl req -new -newkey rsa:2048 -nodes -keyout fixture/leaf.key -out fixture/leaf.csr -subj '/CN=portable.example.test' >/dev/null 2>&1
openssl x509 -req -in fixture/leaf.csr -CA fixture/inter.pem -CAkey fixture/inter.key -CAcreateserial -out fixture/leaf.pem -days 1 -sha256 -extfile fixture/leaf.ext >/dev/null 2>&1
openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout fixture/ec.key -out fixture/ec.csr -subj '/CN=portable.example.test' >/dev/null 2>&1
openssl x509 -req -in fixture/ec.csr -CA fixture/inter.pem -CAkey fixture/inter.key -CAcreateserial -out fixture/ec.pem -days 1 -sha256 -extfile fixture/leaf.ext >/dev/null 2>&1
for n in root inter leaf ec;do openssl x509 -in "fixture/$n.pem" -outform der -out "fixture/$n.der";done
for n in leaf ec root;do openssl pkcs8 -topk8 -nocrypt -in "fixture/$n.key" -outform der -out "fixture/$n-key.der";done
cat > CMakeLists.txt <<'EOT'
cmake_minimum_required(VERSION 3.16)
project(PortableTlsServerEvaluation C CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_executable(tls-server-probe "${HERE}/tls-client.cpp" "${HERE}/tls-server.cpp" "${HERE}/tls-server-probe.cpp")
target_compile_options(tls-server-probe PRIVATE -Wall -Wextra -Werror -Wframe-larger-than=4096)
target_link_libraries(tls-server-probe PRIVATE mbedtls pthread)
EOT
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DHERE="$here" > configure.log 2>&1
cmake --build build --parallel "${JOBS:-2}" > build.log 2>&1
./build/tls-server-probe "$PWD/fixture" | tee native.log
readelf -d build/tls-server-probe | grep NEEDED | tee dependencies.log
! grep -Ei 'NEEDED.*(libssl|libcrypto)' dependencies.log
export DOTNET_ROOT="$sdk" DOTNET_CLI_HOME="$PWD/home" HOME="$PWD/home" XDG_RUNTIME_DIR="$PWD/xdg" XDG_DATA_HOME="$PWD/local-data" DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export SSL_CERT_FILE="$PWD/fixture/root.pem" SSL_CERT_DIR="$PWD/empty-root"
refs=();for f in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/*.dll;do refs+=("-r:$f");done
"$DOTNET" exec "$sdk/sdk/11.0.101/Roslyn/bincore/csc.dll" -noconfig -nostdlib -target:exe -nullable:enable -out:"$PWD/managed/TlsServerReference.dll" "${refs[@]}" "$here/TlsServerReference.cs"
printf '%s\n' '{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}' > managed/TlsServerReference.runtimeconfig.json
"$DOTNET" "$PWD/managed/TlsServerReference.dll" "$PWD/fixture" | tee coreclr.log
