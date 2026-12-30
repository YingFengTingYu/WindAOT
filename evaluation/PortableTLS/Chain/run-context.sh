#!/usr/bin/env bash
# Test evaluation-only explicit-root chain ownership/verification context.
# No .NET SDK, network, CMake or changes to any host trust store.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "$1")"
test ! -e "$work"; mkdir -p "$work/mbed"; cd "$work"
cat > rng.cpp <<'EOF'
#include <cstdint>
#include <cerrno>
#include <sys/random.h>
extern "C" int32_t CryptoNative_GetRandomBytes(uint8_t* dst,int32_t n) {
 if(n<0||(!dst&&n))return 0;
 while(n>0){ssize_t got=getrandom(dst,n,0);if(got<0&&errno==EINTR)continue;if(got<=0)return 0;dst+=got;n-=got;}return 1;
}
EOF
export inc="$repo/third_party/mbedtls/include"
export obj="$work/mbed"
find "$repo/third_party/mbedtls/library" -maxdepth 1 -name '*.c' -print0 |
  xargs -0 -P "${JOBS:-4}" -I '{}' sh -c 'gcc -std=gnu11 -O2 -I"$inc" -c "$1" -o "$obj/$(basename "$1" .c).o"' sh '{}' >mbed-build.log 2>&1
ar rcs libmbed.a mbed/*.o
g++ -std=c++11 -O2 -Wall -Wextra -Werror -Wframe-larger-than=4096 -I"$inc" -c "$here/chain-context.cpp" -o chain-context.o
g++ -std=c++11 -O2 -Wall -Wextra -Werror -Wframe-larger-than=4096 -I"$inc" -c "$here/chain-context-probe.cpp" -o chain-context-probe.o
g++ -std=c++11 -O2 -Wall -Wextra -Werror -Wframe-larger-than=4096 -c "$here/stack-pal.cpp" -o stack-pal.o
g++ -std=c++11 -O2 -DDN2CPP_CRYPTO_BACKEND_PORTABLE -I"$inc" -c "$repo/runtime/core/intrinsics/dn2cpp_portable_x509.cpp" -o x509.o
g++ -std=c++11 -O2 -DDN2CPP_CRYPTO_BACKEND_PORTABLE -I"$inc" -c "$repo/runtime/core/intrinsics/dn2cpp_portable_publickey.cpp" -o publickey.o
g++ -std=c++11 -O2 -c rng.cpp -o rng.o
g++ chain-context-probe.o chain-context.o stack-pal.o x509.o publickey.o rng.o libmbed.a -pthread -o chain-context-probe
"$here/fixtures.sh" "$work/fixtures"
./chain-context-probe fixtures | tee context.log
readelf -d chain-context-probe >needed.txt
! grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' needed.txt
