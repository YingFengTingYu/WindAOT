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


def inspect(folder, alpn=False, usage=False):
    project = load(folder / 'windaot.json')
    require(project['app'] == ('ChainUsage' if usage else 'AppSecurity'), 'Wrong probe')
    row = image_record(folder, False)
    build = folder / ('build-' + row['arch'])
    receipt = load(build / 'package.json')
    policy = project['cryptoPolicy']
    tls = policy['nativeTls']
    chain = policy['chainPal']
    if usage:
        require(tls == 'disabled' and chain == 'mbedtls', 'Expected standalone portable chain')
    require(tls in ('disabled', 'mbedtls') and policy['sslStreamPal'] == tls, 'Wrong TLS provider')
    require(chain in ('disabled', 'mbedtls') or (chain == 'framework' and row['model'] == 'uwp'),
            'Wrong chain provider')
    if chain != tls:
        cache = (build / 'CMakeCache.txt').read_text(encoding='utf-8')
        for key, value in (('CHAIN', 'system' if chain == 'framework' else chain), ('TLS', tls)):
            require(f'DN2CPP_{key}_PROVIDER:STRING={value.upper()}' in cache.splitlines(), f'Wrong {key} cache')
    header = (folder / 'generated/generated.h').read_bytes()
    for name, selected in ((b'wa_chain_verify', chain), (b'wa_tls_start', tls)):
        require((b'dn2cpp_pinvoke_' + name + b'_' in header) == (selected == 'mbedtls'), 'Wrong managed route')
    if alpn:
        require(tls == 'mbedtls' and all(b'dn2cpp_pinvoke_wa_tls_' + verb + b'_alpn_' in header
                                        for verb in (b'set', b'get')), 'Missing application protocol negotiation')
    imports = receipt['image']['imports']
    symbols = {name for names in imports.values() for name in names}
    require(not {'sspicli.dll', 'secur32.dll', 'schannel.dll'} & imports.keys(), 'Desktop SSPI')
    require(not {'RtlInitUnicodeString', 'ImpersonateLoggedOnUser', 'RevertToSelf', 'CreateFileW'} & symbols,
            'Desktop-only SDK import')
    require('CreateFile2' in symbols, 'Missing app file route')
    if chain == 'framework':
        require({'CertGetCertificateChain', 'CertVerifyCertificateChainPolicy'} <= symbols, 'Missing system chain')
    if row['model'] == 'uwp' and tls == 'mbedtls':
        require({'BCryptGenRandom', 'NCryptImportKey', 'NCryptExportKey'} <= symbols, 'Missing platform keys')
    if row['model'] != 'uwp':
        require(policy['provider'] == 'mbedtls', '8.x probe needs the portable crypto provider')
        require(b'dn2cpp_pinvoke_wa_app_certificate_validate_' in header, 'Missing certificate parser')
        require(not {'crypt32.dll', 'ncrypt.dll', 'bcrypt.dll', 'bcryptprimitives.dll'} & imports.keys(),
                'Desktop certificate/key library in an 8.x app')
        require(not any(name.startswith(('BCrypt', 'NCrypt', 'CryptAcquire', 'CertGet')) for name in symbols),
                'Unavailable certificate/key import')
        if row['model'] == 'phone80':
            require('rand_s' in imports.get('msvcr110.dll', []), 'Missing Phone 8.0 CRT entropy')
    with ZipFile(build / receipt['package']) as archive:
        names = {unquote(n).replace('\\', '/'): n for n in archive.namelist()}
        directory = 'usage' if usage else 'tls-fixtures'
        fixtures = folder / 'runfiles' / directory
        required = {'root.der', 'rsa.der', 'bad-leaf.der', 'expired.der'}
        if usage:
            required.update({'client-root.der', 'issuer.der', 'client-issuer.der', 'rsa-direct.der',
                             'client-only.der', 'any.der', 'absent.der', 'both.der', 'private.der'})
            require(all(name.endswith('.der') for name in names if name.startswith('usage/')), 'Expected DER only')
        else:
            required.update({'rsa.pk8', 'ec.pk8'})
        require(required <= {p.name for p in fixtures.iterdir()}, 'Missing test fixtures')
        for p in fixtures.iterdir():
            require(p.read_bytes() == archive.read(names[directory + '/' + p.name]), 'Different package fixtures')
    return dict(row, app=project['app'], cryptoPolicy=policy, ilDiet=project['ilDiet'])


def control(folder, row, args):
    enabled = row['cryptoPolicy']['nativeTls'] == 'mbedtls'
    store = row['model'] == 'store'
    chain = row['cryptoPolicy']['chainPal']
    if chain == 'framework':
        require(enabled, 'For UWP system chain without TLS use the SystemChain probe')
        mode = 'mixed'
    elif chain == 'mbedtls':
        mode = 'portable' if enabled else 'chain'
    else:
        mode = 'stream' if enabled else 'disabled'
    if store:
        mode = 'legacy' if mode == 'portable' else 'legacy-' + mode
    expected = {'framework': 18, 'mbedtls': 27, 'disabled': 1}[chain] + (47 if enabled else 3) + (17 if store else 0)
    if enabled and args.alpn:
        mode += '-alpn'
        expected += 10
    if args.usage:
        mode, expected = 'portable', 20
    exit_code = 100 + expected if store else 0
    cmd = [sys.executable, '-B', APPS / 'console_host.py', folder, '--argument', mode + ('-proof' if store else '')]
    if store:
        require(args.kits, 'Pass --kits for Store controls')
        cmd.extend(['--kits', args.kits, '--expected-exit-code', str(exit_code)])
    completed = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
    print(completed.stdout.decode(errors='replace'), flush=True)
    completed.check_returncode()
    summary = re.findall(rb'PASS (?:[\w-]+ )?\d+ (?:security|application policy) checks', completed.stdout)
    label = f'PASS {expected} application policy checks' if args.usage else f'PASS {mode} {expected} security checks'
    if summary or not (store and row['sdk'] == '8.1'):
        require(summary == [label.encode()], 'Wrong control or check count')
    row['unpackagedControl'] = {'mode': mode, 'checks': expected, 'exitCode': exit_code}


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', nargs='+', type=Path)
    parser.add_argument('--controls', action='store_true', help='Run trusted x86/x64 PC objects on this host')
    probes = parser.add_mutually_exclusive_group()
    probes.add_argument('--alpn', action='store_true', help='Include ALPN selection and rejection in TLS controls')
    probes.add_argument('--usage', action='store_true', help='Verify standalone ChainUsage exports instead')
    parser.add_argument('--kits', type=Path)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    records = [inspect(folder, args.alpn, args.usage) for folder in args.exports]
    if args.controls:
        for folder, row in zip(args.exports, records):
            if row['model'] in ('uwp', 'store') and row['arch'] in ('x86', 'x64'):
                control(folder, row, args)
    args.out.write_text(json.dumps(records, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print(f'PASS {len(records)} packages')


if __name__ == '__main__':
    main()
