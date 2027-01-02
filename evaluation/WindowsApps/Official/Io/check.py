"""Run trusted UWP socket controls. --fault intentionally terminates a separate control process."""
import argparse
import json
from pathlib import Path
import re
import subprocess
import sys

APPS = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(APPS))
from evidence import image_record, load
from windows_tools import digest, require

RESULT = b'PASS UwpIo callbacks, context, GC, cancellation, disposal'


def exercise(cmd):
    proc = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
    if proc.returncode or proc.stdout.splitlines().count(RESULT) != 1:
        sys.stdout.buffer.write(proc.stdout)
        raise ValueError('I/O control failed')
    return proc.returncode


def check(export, sha, fault):
    row = image_record(export, False)
    require(row['model'] == 'uwp' and row['arch'] in ('x86', 'x64', 'arm32', 'arm64') and
            row['inputSha256'].lower() == sha,
            'Wrong target or IL')
    receipt = load(export / ('build-' + row['arch']) / 'package.json')
    symbols = {name for names in receipt['image']['imports'].values() for name in names}
    io = {'CreateThreadpoolIo', 'StartThreadpoolIo', 'CancelThreadpoolIo', 'CloseThreadpoolIo', 'CancelIoEx'}
    require(io <= symbols and 'BindIoCompletionCallback' not in symbols, 'Unexpected I/O binding')
    callback = re.compile(rb'void DN2CPP_WIN32_STDCALL ThreadPoolBoundHandle_OnNativeIOCompleted_.*?\n}', re.S)
    matches = [body for file in (export / 'generated').glob('*.cpp') for body in callback.findall(file.read_bytes())]
    require(len(matches) == 1 and all(token in matches[0] for token in (
        b'dn2cpp_gc_ensure_thread_registered()', b'dn2cpp_threadpool_count_io_completion()',
        b'dn2cpp_threadpool_abort_io_callback(error.obj)')), 'Missing native callback safeguards')
    row['ioImports'] = sorted(io)
    row['desktopExit'] = None
    if row['arch'] in ('arm32', 'arm64'):
        return row
    cmd = [sys.executable, '-B', APPS / 'console_host.py', export, '--timeout', '60']
    row['desktopExit'] = exercise(cmd)
    if fault:
        proc = subprocess.run([*cmd, '--argument=--throw-in-callback'], stdout=subprocess.PIPE,
                              stderr=subprocess.STDOUT, timeout=120)
        error = b'Unhandled exception. System.InvalidOperationException: UwpIo callback fault'
        frame = b'System.Threading.ThreadPoolBoundHandle.OnNativeIOCompleted()'
        status = re.search(rb'control\.exe[^\n]+non-zero exit status (\d+)\.', proc.stdout)
        # The native stack decoder has no x86 entry-point lookup.
        require(proc.returncode and error in proc.stdout and (row['arch'] == 'x86' or frame in proc.stdout) and status
                and int(status[1]) != 0 and RESULT not in proc.stdout, 'Unexpected callback failure')
        row['faultControl'] = dict(exit=int(status[1]), diagnostic=error.decode(),
                                   frame=frame.decode() if frame in proc.stdout else None)
    return row


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', type=Path, nargs='+')
    parser.add_argument('--il', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--fault', action='store_true')
    args = parser.parse_args()
    sha = digest(args.il)
    result = dict(inputSha256=sha, jitExit=exercise(['dotnet', args.il]),
                  packages=[check(export, sha, args.fault) for export in args.exports])
    args.out.write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')
