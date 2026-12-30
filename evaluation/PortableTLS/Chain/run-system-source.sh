#!/usr/bin/env bash
# Isolated public certificate store inventory; no trust writes or network.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "${1:?new work directory required}")"
: "${DOTNET:?Set DOTNET to .NET 11.0.101 executable}"
sdk="$(dirname "$(realpath "$DOTNET")")"
test ! -e "$work"
mkdir -p "$work"/{fixture/dir,fixture/bad,fixture/empty,managed,home,xdg,local-data}
chmod 700 "$work/xdg"
"$here/fixtures.sh" "$work/der"
cd "$work"
for n in root inter other; do openssl x509 -inform der -in "der/$n.der" -out "fixture/$n.pem"; done
cat fixture/root.pem fixture/inter.pem fixture/root.pem > fixture/bundle.pem
cp fixture/other.pem fixture/dir/other.pem
ln -s ../bundle.pem fixture/dir/repeated-bundle.pem
ln -s other.pem fixture/dir/other-link.pem
cp der/other.der fixture/dir/non-pem.der
mkdir fixture/dir/nested
printf 'not a certificate\n' > fixture/dir/note
openssl x509 -in fixture/root.pem -addtrust serverAuth -trustout -out fixture/bad/aux.pem
printf '%s\n' '-----BEGIN CERTIFICATE-----' INVALID '-----END CERTIFICATE-----' > fixture/bad/malformed.pem
ln -s nonexistent fixture/bad/dangling.pem
mkfifo fixture/bad/fifo
cat > CMakeLists.txt <<'EOT'
cmake_minimum_required(VERSION 3.16)
project(SystemSourceEvaluation C CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_executable(system-source-probe "${HERE}/system-source.cpp" "${HERE}/system-source-probe.cpp")
target_compile_options(system-source-probe PRIVATE -Wall -Wextra -Werror -Wframe-larger-than=4096)
target_link_libraries(system-source-probe PRIVATE mbedtls pthread)
EOT
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DHERE="$here" > configure.log 2>&1
cmake --build build --parallel "${JOBS:-2}" > build.log 2>&1
./build/system-source-probe "$PWD/fixture" | tee native.log
readelf -d build/system-source-probe > dependencies.log
! grep -Ei 'NEEDED.*(libssl|libcrypto)' dependencies.log
export DOTNET_ROOT="$sdk" DOTNET_CLI_HOME="$PWD/home" HOME="$PWD/home" XDG_RUNTIME_DIR="$PWD/xdg" XDG_DATA_HOME="$PWD/local-data"
export DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
export SSL_CERT_FILE="$PWD/fixture/bundle.pem" SSL_CERT_DIR="$PWD/fixture/dir"
refs=(); for f in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/*.dll; do refs+=("-r:$f"); done
"$DOTNET" exec "$sdk/sdk/11.0.101/Roslyn/bincore/csc.dll" -noconfig -nostdlib -target:exe -nullable:enable -out:"$PWD/managed/SystemSourceReference.dll" "${refs[@]}" "$here/SystemSourceReference.cs"
printf '%s\n' '{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}' > managed/SystemSourceReference.runtimeconfig.json
"$DOTNET" "$PWD/managed/SystemSourceReference.dll" "$PWD/der" | tee coreclr.log
