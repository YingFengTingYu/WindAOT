"""Verify portable certificate exports and optionally relink PC objects for local controls."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
from zipfile import ZipFile

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load
from windows_tools import require


def inspect(folder):
    project = load(folder / 'windaot.json')
    row = image_record(folder, False)
    require(project['app'] == 'CertificateInfo' and row['model'] in ('store', 'phone80', 'phone81'), 'Wrong probe')
    policy = project['cryptoPolicy']
    require(policy == dict(provider='mbedtls', nativeTls='disabled', chainPal='disabled', sslStreamPal='disabled'),
            'Unexpected provider policy')
    build = folder / ('build-' + row['arch'])
    receipt = load(build / 'package.json')
    symbols = receipt['image']['imports']
    require(not {'crypt32.dll', 'ncrypt.dll', 'bcrypt.dll'} & symbols.keys(), 'Unavailable crypto DLL')
    require(not any(s.startswith(('CertOpen', 'CryptQuery', 'PFXImport', 'NCrypt', 'BCrypt'))
                    for names in symbols.values() for s in names), 'Unavailable crypto import')
    with ZipFile(build / receipt['package']) as archive:
        for filename in ('names.der', 'public.pfx'):
            path = 'certificates/' + filename
            require(archive.read(path) == (folder / 'runfiles' / path).read_bytes(), 'Different fixture: ' + filename)
    return dict(row, cryptoPolicy=policy, ilDiet=project['ilDiet'])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', nargs='+', type=Path)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--kits', type=Path, help='Also run desktop controls using this Store SDK tree')
    args = parser.parse_args()
    rows = [inspect(p) for p in args.exports]
    if args.kits:
        for p, row in zip(args.exports, rows):
            if row['model'] != 'store' or row['arch'] not in ('x86', 'x64'):
                continue
            result = subprocess.run([sys.executable, '-B', APPS / 'console_host.py', p, '--kits', args.kits,
                                     '--argument', 'portable-proof', '--expected-exit-code', '118'],
                                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
            print(result.stdout.decode(errors='replace'))
            result.check_returncode()
            lines = result.stdout.splitlines()
            require(b'PASS control exit code 118' in lines, 'Unverified exit code')
            if row['sdk'] != '8.1' or any(s.startswith(b'PASS common') for s in lines):
                require(b'PASS 18 certificate checks' in lines, 'Incomplete assertions')
            row['unpackagedControl'] = dict(checks=18, exitCode=118)
    args.out.write_text(json.dumps(rows, indent=2) + '\n', encoding='utf8', newline='\n')
    print('PASS', len(rows), 'certificate packages')


if __name__ == '__main__':
    main()
