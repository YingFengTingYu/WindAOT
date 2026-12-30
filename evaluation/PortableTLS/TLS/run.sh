#!/usr/bin/env bash
# Local in-memory fixture only. No host trust edits or network.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "${1:?new work directory required}")"
: "${DOTNET:?Set DOTNET to .NET 11.0.101 executable}"
sdk="$(dirname "$(realpath "$DOTNET")")"
test ! -e "$work"; mkdir -p "$work"/{fixtures,managed,home,xdg,local-data,empty-root}
chmod 700 "$work/xdg"; cd "$work";umask 077
trap 'rm -f -- "$work"/fixtures/*.key "$work"/fixtures/*.csr "$work"/fixtures/*.srl "$work"/fixtures/*.ext' EXIT
openssl req -x509 -newkey rsa:2048 -nodes -keyout fixtures/root.key -out fixtures/root.pem -subj '/CN=TLS local fixture root' -days 2 -sha256 -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' >/dev/null 2>&1
openssl req -x509 -newkey rsa:2048 -nodes -keyout fixtures/other.key -out fixtures/other.pem -subj '/CN=TLS wrong fixture root' -days 2 -sha256 -addext 'basicConstraints=critical,CA:TRUE' -addext 'keyUsage=critical,keyCertSign,cRLSign' >/dev/null 2>&1
openssl req -new -newkey rsa:2048 -nodes -keyout fixtures/leaf.key -out fixtures/leaf.csr -subj '/CN=portable.example.test' >/dev/null 2>&1
printf '%s\n' 'basicConstraints=critical,CA:FALSE' 'keyUsage=critical,digitalSignature' 'extendedKeyUsage=serverAuth' 'subjectAltName=DNS:portable.example.test' > fixtures/leaf.ext
openssl x509 -req -in fixtures/leaf.csr -CA fixtures/root.pem -CAkey fixtures/root.key -CAcreateserial -out fixtures/leaf.pem -days 1 -sha256 -extfile fixtures/leaf.ext >/dev/null 2>&1
for n in root other;do openssl x509 -in "fixtures/$n.pem" -outform der -out "fixtures/$n.der";done
cat > CMakeLists.txt <<'EOT'
cmake_minimum_required(VERSION 3.16)
project(PortableTlsEvaluation C CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_executable(tls-client-probe "${HERE}/tls-client.cpp" "${HERE}/tls-client-probe.cpp")
target_compile_options(tls-client-probe PRIVATE -Wall -Wextra -Werror -Wframe-larger-than=4096)
target_link_libraries(tls-client-probe PRIVATE mbedtls pthread)
EOT
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DHERE="$here" > configure.log 2>&1
cmake --build build --parallel "${JOBS:-2}" > build.log 2>&1
./build/tls-client-probe "$PWD/fixtures" "$PWD/fixtures/other.der" | tee native.log
readelf -d build/tls-client-probe | grep NEEDED | tee dependencies.log
! grep -Ei 'NEEDED.*(libssl|libcrypto)' dependencies.log
export DOTNET_ROOT="$sdk" DOTNET_CLI_HOME="$PWD/home" HOME="$PWD/home" XDG_RUNTIME_DIR="$PWD/xdg" XDG_DATA_HOME="$PWD/local-data" DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export SSL_CERT_FILE="$PWD/fixtures/root.pem" SSL_CERT_DIR="$PWD/empty-root"
refs=(); for f in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/*.dll; do refs+=("-r:$f"); done
"$DOTNET" exec "$sdk/sdk/11.0.101/Roslyn/bincore/csc.dll" -noconfig -nostdlib -target:exe -nullable:enable -out:"$PWD/managed/TlsStreamReference.dll" "${refs[@]}" "$here/TlsStreamReference.cs"
printf '%s\n' '{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}' > managed/TlsStreamReference.runtimeconfig.json
"$DOTNET" "$PWD/managed/TlsStreamReference.dll" "$PWD/fixtures" "$PWD/fixtures/other.der" | tee coreclr.log
