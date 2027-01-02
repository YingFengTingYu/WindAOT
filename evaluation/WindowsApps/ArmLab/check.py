"""Audit ARM32 exports before signing, then verify the signed payloads and guest results."""
import argparse
import json
from pathlib import Path
import re
import sys

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load, verify_signed_copy
from windows_tools import digest, require


def preflight(root, cases):
    rows = []
    for stem, arg in cases.items():
        require(re.fullmatch(r'[A-Za-z0-9]{1,32}', stem) and re.fullmatch(r'[A-Za-z0-9-]*', arg), 'Invalid test ID')
        folder = root / stem
        project = load(folder / 'windaot.json')
        name = project['windowsPackage']
        require(name['name'] == 'WindAOT.Bcl.' + stem and name['publisher'] == 'CN=WindAOT Development',
                'Unexpected package identity')
        row = image_record(folder, False)
        require(row['arch'] == 'arm32' and row['model'] in ('uwp', 'store'), 'Expected ARM32 PC AppX')
        if project['app'] == 'UwpFiles':
            image = load(folder / 'build-arm32/package.json')['image']
            imports = {name for names in image['imports'].values() for name in names}
            if 'StartThreadpoolIo' in imports:
                require(row['model'] == 'uwp' and {'CreateThreadpoolIo', 'CancelThreadpoolIo'} <= imports,
                        'Missing overlapped I/O implementation')
                row['asyncIO'] = True
        rows.append(dict(row, id=stem, app=project['app'], argument=arg, cryptoPolicy=project['cryptoPolicy']))
    require(rows and len(rows) == len({row['id'].casefold() for row in rows}), 'Empty or duplicate test ID')
    return rows


def assertions(row, out, err):
    app, arg = row['app'], row['argument']
    require(not any(s.startswith(('FAIL', 'Unhandled exception')) for s in out + err), 'Test failure after Main=0')
    if app == 'OfficialFacts':
        cases = load(APPS / 'Official/manifest.json')['cases']
        expected = ['PASS ' + c['id'] for c in cases if c['type'].startswith('System.Security.Cryptography.')]
        require(len(expected) == 8 and out == expected, 'Missing or unexpected upstream Fact')
    elif app in ('AppSecurity', 'SystemChain'):
        if app == 'SystemChain':
            expected, count = 'PASS SystemChain 28', 28
        else:
            count = {'portable': 74, 'legacy': 91, 'disabled': 4, 'portable-alpn': 84, 'legacy-alpn': 101}[arg]
            expected = f'PASS {arg} {count} security checks'
            if arg.endswith('-alpn'):
                for version in ('Tls12', 'Tls13'):
                    for test in ('rsa sync alpn', 'ec async unselected', 'rsa async disjoint'):
                        require(any(f'{version} {test}' in line for line in err), 'Missing ALPN scenario')
        require(out == [expected] and sum(s.startswith('PASS ') for s in err) == count, 'Wrong assertion count')
    elif app == 'CertificateInfo':
        require(arg == 'portable' and len(out) == 19 and out[-1] == 'PASS 18 certificate checks' and
                all(line.startswith('PASS ') for line in out), 'Incomplete certificate result')
    elif app == 'ChainUsage':
        require(arg == 'portable' and len(out) == 21 and out[-1] == 'PASS 20 application policy checks' and
                all(line.startswith('PASS ') for line in out) and len(set(out)) == len(out) and
                {'PASS restricted issuer', 'PASS restricted root', 'PASS time and purpose failures retained',
                 'PASS reject malformed OID'} <= set(out), 'Incomplete application policy result')
    else:
        markers = {
            'BclBehavior': ['PASS monitor, thread statics, task and event', 'PASS invariant globalization',
                            'PASS reflection and dynamic code policy'],
            'WindowsMapping': ['PASS WindowsMapping Unicode'],
            'UwpFiles': ['File read and write OK', 'Recursive directory enumeration and filtering OK', 'PASS UwpFiles'],
            'Crypto': ['System RNG passed', 'SHA-256 and HMAC-SHA256 passed', 'AES block modes passed',
                       'AES GCM and CCM passed', 'PBKDF2 passed'],
            'CryptoKeys': ['RSA PKCS#8, SPKI, PKCS#1, OAEP and PSS passed',
                           'ECDSA P-256, P-384 and P-521 PKCS#8, SEC1, SPKI and signatures passed', 'Key disposal passed'],
        }
        if row.get('asyncIO'):
            markers['UwpFiles'].append('PASS overlapped file write, flush, cancelled read, exact read, EOF and reopen')
            require(sum(bool(re.fullmatch(r'Directory errors normalized=\d+ opened=\d+ id=\d+', line))
                        for line in out) == 1, 'Missing directory query diagnostics')
        require(all(out.count(marker) == 1 for marker in markers[app]), 'Incomplete test log')


def execution(folder, row, status, legacy_runner):
    stem = row['id']
    log, stdout, stderr, result = [folder / (stem + suffix + '.txt')
                                   for suffix in ('', '-stdout', '-stderr', '-result')]
    text = log.read_text(encoding='utf8')
    names = re.findall(r'^installed (\S+)$', text, re.M)
    require(len(names) == 1 and names[0].startswith('WindAOT.Bcl.' + stem + '_') and
            re.findall(r'^removed (\S+)$', text, re.M) == names and
            text.count('deployment status=1 hr=00000000 extended=00000000') == 2, 'Install/remove failed')
    pid, = re.findall(r'^activated pid=(\d+)$', text, re.M)
    require(int(pid) > 0, 'No activation')
    process = re.findall(r'^TokenIsAppContainer=(\d+)\nwait=(\d+) exit=([0-9a-f]{8})$', text, re.M)
    sandbox = code = None
    if process:
        (token, wait, value), = process
        require(wait == '0' and token == '1', 'No completed AppContainer process')
        sandbox, code = int(token), int(value, 16)
    else:
        require('activation failure 80070057' in text, 'Unexpected process lookup failure')
    reported = re.findall(r'^package (\S+)$', text, re.M)
    require(reported == names or (not reported and (not process or legacy_runner)),
            'Missing or mismatched activated process package identity')
    main = int(result.read_bytes())
    out, err = [p.read_text(encoding='utf8').splitlines() for p in (stdout, stderr)]
    if main == 0:
        assertions(row, out, err)
    strict = main == 0 and code == 0 and sandbox == 1
    require(status == (0 if strict else 7) and (('PASS ' + stem) in text.splitlines()) == strict,
            'Inconsistent runner status')
    details = dict(pid=int(pid), packageIdentityChecked=bool(reported), tokenIsAppContainer=sandbox,
                   exitCode=code, mainResult=main, runnerStatus=status, removed=True, strictPass=strict,
                   stdout=out, stderrPassCount=sum(s.startswith('PASS ') for s in err),
                   processLogSha256=digest(log), stdoutSha256=digest(stdout), stderrSha256=digest(stderr))
    if not process:
        details['processLookupError'] = '0x80070057'
    if main:
        details['exceptions'] = [line.split(':')[0] for line in err if line.startswith('Unhandled exception')]
        if 'System.TimeoutException: TLS pipe read' in err:
            details['exceptions'].append('System.TimeoutException: TLS pipe read')
            details['lastAssertion'] = next((s for s in reversed(err) if s.startswith('PASS ')), None)
    return details


def report(root, lab, rows, legacy_runner):
    require(load(lab / 'verified.json') == rows, 'Exports changed after static checks')
    signed = load(lab / 'signed.json')
    folder, send = lab / 'results', lab / 'Send'
    batch = (send / 'Test.cmd').read_text(encoding='ascii')
    run = (folder / 'run.txt').read_text(encoding='ascii')
    os_version, = re.findall(r'Microsoft Windows \[Version ([\d.]+)\]', run)
    statuses = re.findall(r'^(\w+) (\d+) \d{1,2}:\d\d:\d\d\.\d\d *$', run, re.M)
    require(run.strip().endswith('COMPLETE') and len(rows) == len(statuses) == len(signed), 'Incomplete run')
    tests = []
    for row, package, (stem, status) in zip(rows, signed, statuses):
        require(row['id'] == package['id'] == stem and
                f"Run.exe {stem} {row['argument']} >..\\OUT\\{stem}.txt 2>&1" in batch.splitlines(), 'Wrong test')
        build = root / stem / 'build-arm32'
        verify_signed_copy(build / load(build / 'package.json')['package'], send / (stem + '.appx'), package['sha256'])
        fields = ('id', 'app', 'argument', 'model', 'sdk', 'cryptoPolicy', 'inputSha256', 'manifestSha256',
                  'exeSha256', 'imports', 'importsSha256', 'packageSha256')
        tests.append(dict({k: row[k] for k in fields}, signedSha256=package['sha256'],
                          activation=execution(folder, row, int(status), legacy_runner)))
    require(all(row['runtime'] == rows[0]['runtime'] for row in rows), 'Inconsistent runtime pack')
    return dict(windows=os_version, arch='arm32', runtime=rows[0]['runtime'], runnerSha256=digest(send / 'Run.exe'),
                runLogSha256=digest(folder / 'run.txt'), tests=tests)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--exports', required=True, type=Path)
    parser.add_argument('--lab', required=True, type=Path)
    parser.add_argument('--out', type=Path, help='After the run, write the complete report including failures')
    parser.add_argument('--legacy-runner', action='store_true',
                        help='Read archived results from the initial runner without GetPackageFullName')
    args = parser.parse_args()
    rows = preflight(args.exports, load(args.lab / 'cases.json'))
    if not args.out:
        with (args.lab / 'verified.json').open('x', encoding='utf8', newline='\n') as file:
            json.dump(rows, file, indent=2)
        print('Checked', len(rows), 'unsigned packages')
        return
    data = report(args.exports, args.lab, rows, args.legacy_runner)
    args.out.write_text(json.dumps(data, indent=2, ensure_ascii=False) + '\n', encoding='utf8', newline='\n')
    done = [row['activation'] for row in data['tests']]
    strict = sum(r['strictPass'] for r in done)
    print(len(done), 'activated,', sum(r['mainResult'] == 0 for r in done), 'Main=0,', strict, 'strict passes')
    if strict != len(done):
        raise SystemExit(1)


if __name__ == '__main__':
    main()
