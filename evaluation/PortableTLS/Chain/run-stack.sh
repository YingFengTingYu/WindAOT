#!/usr/bin/env bash
# Run real-certificate ownership tests with vendored Mbed TLS. No system trust.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "$1")"
test ! -e "$work"; mkdir -p "$work"; cd "$work"
"$here/fixtures.sh" "$work/fixtures"
cat > rng.cpp <<'EOT'
#include <cstdint>
#include <cerrno>
#include <sys/random.h>
extern "C" int32_t CryptoNative_GetRandomBytes(uint8_t* dst,int32_t n) {
    if (n<0 || (!dst && n)) return 0;
    while(n>0) { ssize_t got=getrandom(dst,n,0); if(got<0&&errno==EINTR) continue; if(got<=0)return 0; dst+=got;n-=got; }
    return 1;
}
EOT
cat > CMakeLists.txt <<'EOT'
cmake_minimum_required(VERSION 3.16)
project(PortableChainStack C CXX)
set(CMAKE_CXX_STANDARD 11)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_library(pal STATIC "${REPO}/runtime/core/intrinsics/dn2cpp_portable_x509.cpp"
    "${REPO}/runtime/core/intrinsics/dn2cpp_portable_publickey.cpp"
    "${PROBE_DIR}/stack-pal.cpp" rng.cpp)
target_compile_definitions(pal PRIVATE DN2CPP_CRYPTO_BACKEND_PORTABLE)
target_link_libraries(pal PUBLIC mbedtls pthread)
add_executable(stack-probe "${PROBE_DIR}/stack-probe.cpp")
target_compile_options(stack-probe PRIVATE -Wall -Wextra -Werror -Wframe-larger-than=4096)
set_source_files_properties("${PROBE_DIR}/stack-pal.cpp" PROPERTIES COMPILE_OPTIONS "-Wall;-Wextra;-Werror;-Wframe-larger-than=4096")
target_link_libraries(stack-probe PRIVATE pal)
EOT
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DPROBE_DIR="$here" >configure.log 2>&1
cmake --build build --parallel "${JOBS:-2}" >build.log 2>&1
build/stack-probe fixtures/root.der fixtures/leaf.der | tee stack.log
readelf -d build/stack-probe > needed.txt
! grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' needed.txt
