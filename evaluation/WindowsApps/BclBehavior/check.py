"""Recheck BclBehavior packages. Use --run-controls only for trusted local builds."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load
from windows_tools import digest, require


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', type=Path, nargs='+')
    parser.add_argument('--il', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--run-controls', action='store_true', help='Run JIT baseline and desktop PC controls')
    parser.add_argument('--store-kits', type=Path)
    args = parser.parse_args()
    report = dict(inputSha256=digest(args.il), jitExit=None, packages=[])
    for folder in args.exports:
        project = load(folder / 'windaot.json')
        row = image_record(folder, False)
        require(project['app'] == 'BclBehavior' and row['inputSha256'].lower() == report['inputSha256'],
                'Different managed input')
        require(project['invariantGlobalization'] and project['predefinedCulturesOnly'],
                'Unexpected globalization policy')
        require(not project['runtimeDirectives'] and all('BclBehavior' not in root for root in project['reflectionRoots']),
                'Unexpected extra reflection roots')
        sites = folder / 'generated/reflection-unrecognized.tsv'
        rows = sites.read_text('utf-8').splitlines() if sites.exists() else []
        row['reflectionWarnings'] = dict(total=len(rows), user=sum('\tBclBehavior\t' in s for s in rows))
        row['desktopExit'] = None
        report['packages'].append(row)
    if args.run_controls:
        subprocess.run(['dotnet', args.il, '--jit'], check=True, timeout=60)
        report['jitExit'] = 0
        for folder, row in zip(args.exports, report['packages']):
            if row['arch'] not in ('x86', 'x64') or row['model'] not in ('uwp', 'store'):
                continue
            cmd = [sys.executable, '-B', APPS / 'console_host.py', folder]
            if row['model'] == 'store' and args.store_kits:
                cmd.extend(['--kits', args.store_kits])
            subprocess.run(cmd, check=True, timeout=180)
            row['desktopExit'] = 0
    args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
