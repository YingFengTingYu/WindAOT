#!/usr/bin/env bash
# Isolated alternate-clock Mbed TLS build. No production config or system clock changes.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
repo="$(cd "$here/../../.." && pwd)"
work="$(realpath -m "$1")"
test ! -e "$work"; mkdir -p "$work/mbed"; cd "$work"
"$here/fixtures.sh" "$work/fixtures"
export inc="$repo/third_party/mbedtls/include" obj="$work/mbed" hook="$here/clock-hook.h"
find "$repo/third_party/mbedtls/library" -maxdepth 1 -name '*.c' -print0 |
 xargs -0 -P "${JOBS:-4}" -I '{}' sh -c 'gcc -std=gnu11 -O2 -DMBEDTLS_PLATFORM_TIME_MACRO=windchain_eval_clock -include "$hook" -I"$inc" -c "$1" -o "$obj/$(basename "$1" .c).o"' sh '{}' >mbed-build.log 2>&1
ar rcs libmbed-clock.a mbed/*.o
g++ -std=c++11 -O2 -Wall -Wextra -Werror -Wframe-larger-than=4096 -DMBEDTLS_PLATFORM_TIME_MACRO=windchain_eval_clock -include "$hook" -I"$inc" "$here/verification-clock.cpp" "$here/verification-clock-probe.cpp" libmbed-clock.a -pthread -o verification-clock-probe
./verification-clock-probe "$work/fixtures" | tee clock.log
openssl x509 -inform DER -in "$work/fixtures/root.der" -out root.pem
while read -r marker name instant expected flags exclusive; do
  set +e
  openssl verify -check_ss_sig -attime "$instant" -CAfile root.pem root.pem > "openssl-$name.log" 2>&1
  rc=$?
  set -e
  if [ "$expected" = 1 ]; then test "$rc" = 0; else test "$rc" != 0; fi
  printf 'PASS independent OpenSSL boundary %s (exit %s)\n' "$name" "$rc"
done < <(grep '^CASE ' clock.log) | tee openssl-clock.log
test "$(grep -c '^PASS independent OpenSSL boundary' openssl-clock.log)" = 6
readelf -d verification-clock-probe >needed.txt
! grep -Ei 'NEEDED.*(libssl|libcrypto|System.Security.Cryptography.Native.OpenSsl)' needed.txt
