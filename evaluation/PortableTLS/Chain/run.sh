#!/usr/bin/env bash
# Reproduce independent native chain feasibility test and stock CLR reference.
# No host trust modifications, no external network, no WindAOT runtime activation.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "$1")"
: "${DOTNET:?Set DOTNET to .NET 11 executable}"
sdk="$(dirname "$(realpath "$DOTNET")")"
test ! -e "$work"; mkdir -p "$work/managed"
export DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE=1 DOTNET_SKIP_FIRST_TIME_EXPERIENCE=1 DOTNET_NOLOGO=1
"$here/fixtures.sh" "$work/fixtures"
cat > "$work/CMakeLists.txt" <<'EOT'
cmake_minimum_required(VERSION 3.16)
project(PortableChainExperiment C CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_executable(chain-probe "${PROBE_DIR}/verify.cpp")
target_compile_options(chain-probe PRIVATE -Wall -Wextra -Werror -Wframe-larger-than=4096)
target_link_libraries(chain-probe PRIVATE mbedtls pthread)
EOT
cmake -S "$work" -B "$work/build" -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DPROBE_DIR="$here" > "$work/configure.log" 2>&1
cmake --build "$work/build" --parallel "${JOBS:-2}" > "$work/build.log" 2>&1
"$work/build/chain-probe" "$work/fixtures" | tee "$work/native.log"
refs=()
for f in "$sdk"/packs/Microsoft.NETCore.App.Ref/11.0.1/ref/net11.0/*.dll; do refs+=("-r:$f"); done
"$DOTNET" exec "$sdk/sdk/11.0.101/Roslyn/bincore/csc.dll" -noconfig -nostdlib -target:exe -nullable:enable -out:"$work/managed/Reference.dll" "${refs[@]}" "$here/Reference.cs"
printf '%s\n' '{"runtimeOptions":{"tfm":"net11.0","framework":{"name":"Microsoft.NETCore.App","version":"11.0.1"}}}' > "$work/managed/Reference.runtimeconfig.json"
"$DOTNET" "$work/managed/Reference.dll" "$work/fixtures" | tee "$work/coreclr.log"
diff -u <(grep '^PASS' "$work/coreclr.log") <(grep '^PASS' "$work/native.log" | grep -v '^PASS required revocation unsupported$')
readelf -d "$work/build/chain-probe" > "$work/needed.txt"
! grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' "$work/needed.txt"
echo 'PASS native and stock CoreCLR shared cases match; required revocation remains unsupported.'
