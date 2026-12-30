#!/usr/bin/env bash
# No host OpenSSL libraries are linked. openssl CLI creates isolated test certs.
set -euo pipefail
root="$(cd "$(dirname "$0")/../.." && pwd)"
out="$(mktemp -d "${TMPDIR:-/tmp}/wind-tls-probe.XXXXXXXX")"
trap 'rm -rf -- "$out"' EXIT
cc="${CC:-gcc}"
cxx="${CXX:-g++}"
vendor="$root/third_party/mbedtls"
mkdir -p "$out/obj"
export cc vendor out
find "$vendor/library" -maxdepth 1 -name '*.c' -print0 |
  xargs -0 -P "${JOBS:-4}" -I '{}' bash -c '"$cc" -std=c11 -O2 -fPIC -ffunction-sections -fdata-sections -I"$vendor/include" -c "$1" -o "$out/obj/$(basename "$1" .c).o"' _ '{}'
ar rcs "$out/libmbedtls.a" "$out"/obj/*.o
"$cxx" -std=c++11 -O2 -ffunction-sections -fdata-sections -I"$vendor/include" \
  "$root/evaluation/PortableTLS/probe.cpp" "$out/libmbedtls.a" -Wl,--gc-sections -pthread -o "$out/probe"
cd "$out"
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=WindAOT Probe CA' \
  -keyout ca.key -out ca.pem 2>/dev/null
openssl req -x509 -newkey rsa:2048 -nodes -days 2 -subj '/CN=Untrusted Probe CA' \
  -keyout other.key -out other.pem 2>/dev/null
cat > server.ext <<'EXT'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature,keyEncipherment
extendedKeyUsage=serverAuth
subjectAltName=DNS:localhost
EXT
openssl req -new -newkey rsa:2048 -nodes -subj '/CN=localhost' -keyout rsa.key -out rsa.csr 2>/dev/null
openssl ecparam -name prime256v1 -genkey -noout -out ec.key
openssl req -new -key ec.key -subj '/CN=localhost' -out ec.csr
for key in rsa ec; do
  openssl x509 -req -in "$key.csr" -CA ca.pem -CAkey ca.key -CAcreateserial -days 2 -extfile server.ext -out "$key.pem" 2>/dev/null
done
for i in 1 2 3; do
  ./probe ca.pem other.pem rsa.pem rsa.key ec.pem ec.key
done
echo 'ELF dynamic dependencies:'
readelf -d ./probe | grep NEEDED
if readelf -d ./probe | grep -Ei 'NEEDED.*lib(ssl|crypto)'; then
  echo 'Unexpected dynamic OpenSSL dependency' >&2; exit 1
fi
echo "static Mbed TLS archive: $(stat -c %s libmbedtls.a) bytes"
strip --strip-unneeded ./probe
echo "stripped probe executable: $(stat -c %s probe) bytes"
