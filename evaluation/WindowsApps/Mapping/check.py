"""Check WindowsMapping exports, optionally relinking trusted Store objects on the desktop."""
import argparse
import json
from pathlib import Path
import subprocess
import sys
import tempfile

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load, summarize
from windows_tools import require


def inspect(folder, control=False, row=None):
    project = load(folder / 'windaot.json')
    require(project['app'] == 'WindowsMapping', 'Wrong probe')
    if row is None:
        row = image_record(folder, False)
    model = row['model']
    if control:
        require(model == 'store' and row['arch'] in ('x86', 'x64'), 'Expected a PC Store control')
    bindings = {b['method'] for b in project['windowsPackage'].get('bindings', [])}
    require(bindings == (set() if control else {'get_Current', 'get_LocalFolder', 'get_Path'}),
            'Wrong storage variant')

    portable = any(b'dn2cpp_mmap_create_from_file(' in p.read_bytes()
                   for p in (folder / 'generated').glob('*.cpp'))
    require(portable == (model != 'uwp'), 'Wrong generated mapping route')
    image = load(folder / ('build-' + row['arch']) / 'package.json')['image']
    # image_record compared these imports with the actual packaged PE.
    symbols = {name for names in image['imports'].values() for name in names}
    common = {'FlushViewOfFile', 'UnmapViewOfFile'}
    framework = {'CreateFileMappingW', 'MapViewOfFile'}
    app = {'CreateFileMappingFromApp', 'MapViewOfFileFromApp'}
    expected = {'uwp': framework | common, 'store': app | common, 'phone80': set(), 'phone81': set()}
    found = symbols & (framework | common | app)
    require(found == expected[model], f'Wrong {model} mapping imports: {found}')
    if model == 'store':
        require({'_wsopen_s', '_wunlink'} <= symbols, 'Missing UTF-16 CRT imports')
        if row.get('activation'):
            require({'CreateFile2', '_open_osfhandle', '_chsize_s'} <= symbols,
                    'Missing Store file creation support')
    if run := row.get('activation'):
        require(run.get('tokenIsAppContainer') and run.get('packageRemoved') and
                run['stdout'] == ['PASS WindowsMapping Unicode', 'PASS WindowsMapping creation modes'],
                'Expected both LocalFolder checks in a signed app')
    row['mappingImports'] = sorted(found)
    row['portableMapping'] = portable
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', type=Path, nargs='+')
    parser.add_argument('--control', type=Path, action='append', default=[])
    parser.add_argument('--activation', type=Path, action='append', default=[])
    parser.add_argument('--kits', type=Path, help='Store kits for desktop controls')
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    records = summarize([], args.exports, args.activation)['windaot']
    by_hash = {row['packageSha256']: row for row in records}
    report = {'packages': [], 'desktopControls': []}
    for folder in args.exports:
        build = folder / ('build-' + load(folder / 'windaot.json')['target'])
        key = load(build / 'package.json')['sha256'].lower()
        require(key in by_hash, 'Missing or duplicate mapping export')
        report['packages'].append(inspect(folder, row=by_hash.pop(key)))
    for folder in args.control:
        require(args.kits, 'Use --kits with --control')
        row = inspect(folder, True)
        with tempfile.TemporaryDirectory() as root:
            subprocess.run([sys.executable, '-B', APPS / 'console_host.py', folder, '--kits',
                            args.kits, '--argument', root], check=True)
            require(not any(Path(root).iterdir()), 'File left after control')
        row['desktopExit'] = 0
        report['desktopControls'].append(row)
    args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
