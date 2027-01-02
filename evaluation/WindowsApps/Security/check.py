"""Re-read each security probe's PE and package before any optional desktop control."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys
from urllib.parse import unquote
from zipfile import ZipFile

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load
from windows_tools import require


def inspect(folder):
    project = load(folder / 'windaot.json')
    require(project['app'] == 'AppSecurity', 'Wrong probe')
    row = image_record(folder, False)
    build = folder / ('build-' + row['arch'])
    receipt = load(build / 'package.json')
    policy = project['cryptoPolicy']
    tls = policy['nativeTls']
    require(tls in ('disabled', 'mbedtls') and policy['chainPal'] == policy['sslStreamPal'] == tls,
            'Managed and native provider mismatch')
    header = (folder / 'generated/generated.h').read_bytes()
    for name in (b'wa_chain_verify', b'wa_tls_start'):
        require((b'dn2cpp_pinvoke_' + name + b'_' in header) == (tls == 'mbedtls'), 'Wrong managed route')
    imports = receipt['image']['imports']
    symbols = {name for names in imports.values() for name in names}
    require(not {'sspicli.dll', 'secur32.dll', 'schannel.dll'} & imports.keys(), 'Desktop SSPI')
    require(not {'RtlInitUnicodeString', 'ImpersonateLoggedOnUser', 'RevertToSelf', 'CreateFileW'} & symbols,
            'Desktop-only SDK import')
    require('CreateFile2' in symbols, 'Missing app file route')
    if row['model'] == 'uwp' and tls == 'mbedtls':
        require({'BCryptGenRandom', 'NCryptImportKey', 'NCryptExportKey'} <= symbols, 'Missing platform keys')
    with ZipFile(build / receipt['package']) as archive:
        names = {unquote(n).replace('\\', '/'): n for n in archive.namelist()}
        fixtures = folder / 'runfiles/tls-fixtures'
        required = {'root.der', 'rsa.der', 'bad-leaf.der', 'expired.der', 'rsa.pk8', 'ec.pk8'}
        require(required <= {p.name for p in fixtures.iterdir()}, 'Missing test fixtures')
        for p in fixtures.iterdir():
            require(p.read_bytes() == archive.read(names['tls-fixtures/' + p.name]), 'Different package fixtures')
    return dict(row, cryptoPolicy=policy, ilDiet=project['ilDiet'])


def control(folder, row, args):
    mode = 'portable' if row['cryptoPolicy']['nativeTls'] == 'mbedtls' else 'disabled'
    cmd = [sys.executable, '-B', APPS / 'console_host.py', folder, '--argument', mode]
    if row['model'] == 'store' and args.kits:
        cmd.extend(['--kits', args.kits])
    completed = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    print(completed.stdout.decode(errors='replace'), flush=True)
    completed.check_returncode()
    summary = re.findall(rb'PASS (\w+) (\d+) security checks', completed.stdout)
    expected = 74 if mode == 'portable' else 4
    require(summary == [(mode.encode(), str(expected).encode())], 'Wrong control or check count')
    row['unpackagedControl'] = {'mode': mode, 'checks': expected, 'exitCode': 0}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', nargs='+', type=Path)
    parser.add_argument('--controls', action='store_true', help='Run trusted x86/x64 PC objects on this host')
    parser.add_argument('--kits', type=Path)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    records = [inspect(folder) for folder in args.exports]
    if args.controls:
        for folder, row in zip(args.exports, records):
            if row['model'] in ('uwp', 'store') and row['arch'] in ('x86', 'x64'):
                control(folder, row, args)
    args.out.write_text(json.dumps(records, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print(f'PASS {len(records)} packages')


if __name__ == '__main__':
    main()
