#!/usr/bin/env bash
# Native X509 parser/inspection regression. No network.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
work="$(realpath -m "$1")"
repo="$(cd "$2" && pwd)"
PAL_DIR="${PAL_DIR:-$repo/runtime/core/intrinsics}"
test ! -e "$work"; mkdir -p "$work"; cd "$work"
cat > rng.cpp <<'EOF'
#include <cstdint>
#include <cerrno>
#include <sys/random.h>
extern "C" int32_t CryptoNative_GetRandomBytes(uint8_t* dst,int32_t n) { while(n>0){ ssize_t got=getrandom(dst,n,0);if(got<0&&errno==EINTR)continue;if(got<=0)return 0;dst+=got;n-=got;}return 1;}
EOF
cat > CMakeLists.txt <<'EOF'
cmake_minimum_required(VERSION 3.16)
project(PortableX509Native C CXX)
set(CMAKE_CXX_STANDARD 11)
file(GLOB sources "${REPO}/third_party/mbedtls/library/*.c")
add_library(mbedtls STATIC ${sources})
target_include_directories(mbedtls PUBLIC "${REPO}/third_party/mbedtls/include")
add_library(pal STATIC "${PAL_DIR}/dn2cpp_portable_x509.cpp" "${PAL_DIR}/dn2cpp_portable_publickey.cpp" rng.cpp)
target_compile_definitions(pal PRIVATE DN2CPP_CRYPTO_BACKEND_PORTABLE)
target_link_libraries(pal PUBLIC mbedtls pthread)
add_executable(x509-native "${PROBE_DIR}/native-probe.cpp")
target_link_libraries(x509-native PRIVATE pal)
add_executable(ec-native "${REPO}/evaluation/PortableTLS/Ec/native-probe.cpp")
target_link_libraries(ec-native PRIVATE pal)
add_executable(rsa-native "${REPO}/evaluation/PortableTLS/PublicKey/native-probe.cpp")
target_link_libraries(rsa-native PRIVATE pal)
EOF
cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release -DREPO="$repo" -DPAL_DIR="$PAL_DIR" -DPROBE_DIR="$here" >configure.log 2>&1
cmake --build build --parallel "${JOBS:-2}" >build.log 2>&1
umask 077
trap 'rm -f key.pem' EXIT
openssl req -x509 -newkey rsa:2048 -nodes -keyout key.pem -out cert.pem -subj '/CN=WindAOT Portable Test' -set_serial 0x12345678 -days 2 -sha256 -addext 'basicConstraints=critical,CA:FALSE' -addext 'keyUsage=critical,digitalSignature' >fixture.log 2>&1
openssl x509 -in cert.pem -outform DER -out cert.der
printf 'WindAOT certificate public key test' > message
openssl dgst -sha256 -sign key.pem -out signature message
rm -f key.pem
build/x509-native cert.der cert.pem | tee native-x509.log
build/ec-native | tee native-ec.log
build/rsa-native | tee native-rsa.log
