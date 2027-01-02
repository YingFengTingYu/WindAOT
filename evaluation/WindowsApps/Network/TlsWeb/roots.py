"""Copy only the two selected public roots from the vendored CA bundle."""
from argparse import ArgumentParser
from base64 import b64decode
from hashlib import sha256
from pathlib import Path
import re


BUNDLE = Path(__file__).resolve().parents[4] / 'third_party/cacert/cacert.pem'
ROOTS = {
    'example.der': 'c32ffd9f46f936d16c3673990959434b9ad60aafbb9e7cf33654f144cc1ba143',
    'apple.der': 'cb3ccbb76031e5e0138f8dd39a23f9de47ffc35e43c1144cea27d46a5ab1cb5f',
}


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('directory', type=Path, help='Destination tls-web content directory')
    directory = parser.parse_args().directory
    certificates = {}
    for pem in re.findall(rb'-----BEGIN CERTIFICATE-----(.*?)-----END CERTIFICATE-----',
                          BUNDLE.read_bytes(), re.DOTALL):
        der = b64decode(b''.join(pem.split()), validate=True)
        certificates[sha256(der).hexdigest()] = der
    for digest in ROOTS.values():
        if digest not in certificates:
            raise SystemExit(f'Missing public root {digest} in {BUNDLE}')
    directory.mkdir(parents=True, exist_ok=True)
    for name, digest in ROOTS.items():
        path = directory / name
        if path.exists():
            if path.read_bytes() != certificates[digest]:
                raise SystemExit(f'Refusing to replace different content at {path}')
        else:
            with path.open('xb') as output:
                output.write(certificates[digest])
        print(name, digest)


if __name__ == '__main__':
    main()
