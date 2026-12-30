#!/usr/bin/env bash
# Local-only independent certificates. No host trust store modification.
set -euo pipefail
d="$(realpath -m "$1")"
test ! -e "$d"; mkdir -p "$d"; cd "$d"
umask 077
trap 'rm -f -- *.key *.csr *.srl *.conf *.pem index* serial*; rm -rf -- issued' EXIT
for name in root other; do
    openssl req -x509 -newkey rsa:2048 -nodes -keyout "$name.key" -out "$name.pem" \
        -subj "/CN=$name test-only" -days 2 -sha256 -addext 'basicConstraints=critical,CA:TRUE,pathlen:1' \
        -addext 'keyUsage=critical,keyCertSign,cRLSign' >/dev/null 2>&1
done
cat > inter.conf <<'EOT'
basicConstraints=critical,CA:TRUE,pathlen:0
keyUsage=critical,keyCertSign,cRLSign
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid,issuer
EOT
cat > non-ca.conf <<'EOT'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
subjectKeyIdentifier=hash
authorityKeyIdentifier=keyid,issuer
EOT
cat > server.conf <<'EOT'
basicConstraints=critical,CA:FALSE
keyUsage=critical,digitalSignature
extendedKeyUsage=serverAuth
subjectAltName=DNS:portable.example.test
EOT
sed 's/serverAuth/clientAuth/' server.conf > wrong-usage.conf
csr() {
  openssl req -new -newkey rsa:2048 -nodes -keyout "$1.key" -out "$1.csr" \
      -subj "/CN=$2" >/dev/null 2>&1
}
sign() {
  openssl x509 -req -in "$1.csr" -CA "$2.pem" -CAkey "$2.key" -CAcreateserial \
      -out "$1.pem" -days 1 -sha256 -extfile "$3.conf" >/dev/null 2>&1
}
csr inter 'inter test-only'; sign inter root inter
csr non-ca 'not a CA test-only'; sign non-ca root non-ca
csr leaf portable.example.test; sign leaf inter server
csr wrong-usage portable.example.test; sign wrong-usage inter wrong-usage
csr non-ca-leaf portable.example.test; sign non-ca-leaf non-ca server

# Expired date interval is explicit, rather than altering the host clock.
mkdir issued; : > index.txt; echo 1000 > serial
cat > ca.conf <<'EOT'
[ca]
default_ca = local_ca
[local_ca]
database = index.txt
new_certs_dir = issued
serial = serial
certificate = root.pem
private_key = root.key
default_md = sha256
policy = local_policy
[local_policy]
commonName = supplied
EOT
csr expired portable.example.test
openssl ca -batch -config ca.conf -in expired.csr -out expired.pem \
    -startdate 200101000000Z -enddate 200102000000Z -extfile server.conf >/dev/null 2>&1
for name in root other inter leaf wrong-usage expired non-ca non-ca-leaf; do
  openssl x509 -in "$name.pem" -outform DER -out "$name.der"
done
