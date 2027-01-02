"""Verify and run a trusted local UWP EventSource identity probe."""
import argparse
import json
from pathlib import Path
import subprocess
import sys

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS))
from evidence import image_record, load
from windows_tools import digest, require

PASS = b'PASS EventSource identity 4 workers 257 providers'


def exercise(cmd):
    proc = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
    if proc.returncode or proc.stdout.splitlines().count(PASS) != 1:
        sys.stdout.buffer.write(proc.stdout)
        raise ValueError('Missing or failed EventSource identity check')
    return proc.returncode


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('export', type=Path)
    parser.add_argument('--il', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    row = image_record(args.export, False)
    require(row['model'] == 'uwp' and row['arch'] in ('x86', 'x64') and
            load(args.export / 'windaot.json')['app'] == 'EventSourceIdentity' and
            row['inputSha256'].lower() == digest(args.il), 'Unexpected package or managed input')
    source = Path('runtime/core/intrinsics/dn2cpp_eventsource.cpp')
    exported = args.export / 'native' / source
    require(exported.read_text('utf-8') == (APPS.parents[1] / source).read_text('utf-8'), 'Stale runtime source')
    row['identitySourceSha256'] = digest(exported)
    generated = b'\n'.join(path.read_bytes() for path in (args.export / 'generated').glob('*.cpp'))
    for name in (b'ctor', b'name', b'guid', b'settings'):
        require(b'dn2cpp_eventsource_' + name + b'(' in generated, 'Missing EventSource call')
    control = [sys.executable, '-B', APPS / 'console_host.py', args.export]
    row['jitExit'] = exercise(['dotnet', args.il])
    row['desktopExits'] = [exercise(control) for _ in range(5)]
    row['expected'] = PASS.decode()
    args.out.write_text(json.dumps(row, indent=2) + '\n', encoding='utf-8')
