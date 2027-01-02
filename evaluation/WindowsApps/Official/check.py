"""Recheck a trusted OfficialFacts AppX and run the same Facts under CoreCLR and a PC host."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

from stage import HERE, MANIFEST, PILOT

sys.path.insert(0, str(HERE.parent))
from evidence import image_record, load
from windows_tools import digest, require


def run(command, log, names):
    try:
        proc = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=180)
        output, code = proc.stdout, proc.returncode
    except subprocess.TimeoutExpired as timeout:
        output, code = timeout.stdout or b'', None
    log.write_bytes(output)
    lines = output.decode('utf-8', errors='replace').splitlines()
    statuses = [line for line in lines if line.startswith(('PASS ', 'FAIL '))]
    for line in statuses:
        print(line)
    passed = code == 0 and statuses == ['PASS ' + name for name in names]
    return dict(commandExit=code, timeout=code is None, statuses=statuses, passed=passed)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--work', type=Path, required=True)
    parser.add_argument('--export', type=Path, required=True)
    parser.add_argument('--provider', choices=('mbedtls', 'disabled'), required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    root = args.work.resolve()
    export = args.export.resolve()
    project = load(export / 'windaot.json')
    package = image_record(export, False)
    require(project['app'] == 'OfficialFacts' and package['model'] == 'uwp' and package['arch'] == 'x64',
            'Expected the x64 UWP probe')
    policy = project['cryptoPolicy']
    require(policy['chainPal'] == policy['sslStreamPal'] == policy['nativeTls'] == args.provider,
            'Unexpected provider policy')
    assemblies = {x['Name']: x['Sha256'].lower() for x in project['assemblies']}
    require(set(assemblies) == {'OfficialFacts'} | {Path(p['entry']).stem for p in PILOT['packages']},
            'Unexpected assembly set')
    for name, sha in assemblies.items():
        require(digest(root / 'il' / (name + '.dll')) == sha, f'Changed assembly: {name}')
    names = [case['id'] for case in MANIFEST['cases']]
    require(len(set(names)) == len(names) and names, 'Missing or duplicate test names')
    report = dict(revision=MANIFEST['revision'], manifestSha256=digest(HERE / 'manifest.json'),
                  packages={p['name']: p['sha256'] for p in PILOT['packages']},
                  assemblySha256=assemblies, cryptoPolicy=policy, package=package,
                  adapter='selected direct Facts', selected=len(names))
    report['coreclr'] = run(['dotnet', root / 'il/OfficialFacts.dll'], root / 'reference.log', names)
    report['desktopControl'] = run([sys.executable, '-B', HERE.parent / 'console_host.py', export],
                                   root / (args.provider + '-host.log'), names)
    args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')
    require(report['coreclr']['passed'] and report['desktopControl']['passed'], 'Missing or failed Fact')


if __name__ == '__main__':
    main()
