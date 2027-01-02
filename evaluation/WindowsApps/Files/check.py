"""Test the UWP CoreLib directory adapter with real NTFS handles outside an AppContainer."""
import argparse
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
WINDOWS = HERE.parents[2] / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
sys.path.insert(0, str(HERE.parent))
from evidence import load, summarize
from windows_tools import WindowsTools, require


def inspect(folders, io_controls):
    report = summarize([], folders, [])
    controls = []
    for folder in folders:
        require(load(folder / 'windaot.json')['app'] == 'UwpFiles', 'Wrong probe')
        header = (folder / 'generated/generated.h').read_bytes()
        for name in (b'CloseHandle', b'CreateFileW', b'NtCreateFile', b'NtQueryDirectoryFile'):
            require(b'windaot_' + name in header, 'Missing CoreLib adapter ' + name.decode())
        record, = folder.glob('build-*/package.json')
        receipt = load(record)
        symbols = {s for names in receipt['image']['imports'].values() for s in names}
        require({'CreateFile2', 'CloseHandle'} <= symbols and
                not {'CreateFileW', 'NtCreateFile', 'NtQueryDirectoryFile'} & symbols, 'Wrong PE imports')
        require(('GetFinalPathNameByHandleW' in symbols) == (receipt['model'] == 'uwp'), 'Wrong path lookup')
        if io_controls:
            require(receipt['model'] == 'uwp' and
                    {'CreateThreadpoolIo', 'StartThreadpoolIo', 'CancelThreadpoolIo',
                     'GetFileInformationByHandleEx'} <= symbols, 'Expected UWP overlapped I/O')
            if receipt['arch'] in ('x86', 'x64'):
                controls.append((folder, receipt['sha256']))
    print('PASS directory routes and imports in', len(folders), 'packages')
    # Finish inspecting the complete batch before executing any trusted PC objects.
    if io_controls:
        require(controls, 'No PC control to execute')
    for folder, digest in controls:
        result = subprocess.run([sys.executable, '-B', HERE.parent / 'console_host.py', folder,
                                 '--argument', 'desktop-control'], stdout=subprocess.PIPE, stderr=subprocess.STDOUT)
        log = result.stdout.decode(errors='replace')
        print(log, flush=True)
        result.check_returncode()
        checks = ['Desktop file control', 'Directory errors normalized=0 opened=0 id=0',
                  'PASS overlapped file write, flush, cancelled read, exact read, EOF and reopen',
                  'File read and write OK', 'Recursive directory enumeration and filtering OK',
                  'PASS UwpFiles', 'PASS control exit code 0']
        require([s for s in log.splitlines() if s in checks] == checks,
                'Missing or duplicate control results')
        row, = (r for r in report['windaot'] if r['packageSha256'] == digest)
        row['unpackagedControl'] = dict(argument='desktop-control', exitCode=0, stdout=checks[1:-1])
    return report


def run(cpu, sdk):
    args = argparse.Namespace(kits=Path(os.environ['ProgramFiles(x86)']), vc_tools=None, sdk_root=None,
                              sdk_lib_root=None, vclibs=None)
    tools = WindowsTools(args, cpu, 'uwp', sdk, None)
    tools.env['LIB'] = os.pathsep.join(map(str, (tools.vc / 'lib' / cpu, tools.ucrt, tools.um)))
    with tempfile.TemporaryDirectory(prefix='windaot-files-') as tmp:
        exe = Path(tmp) / 'Directory.exe'
        subprocess.run([tools.tool('cl'), '/nologo', '/EHsc', '/MT', '/O2', '/std:c++17', '/W4', '/WX',
                        '/DWINAPI_FAMILY=WINAPI_FAMILY_APP', '/I' + str(WINDOWS), HERE / 'Directory.cpp',
                        WINDOWS / 'WindowsDirectories.cpp', '/Fe:' + str(exe)], check=True, cwd=tmp, env=tools.env)
        root = Path(tmp) / 'root'
        (root / '风🌿' / 'nested').mkdir(parents=True)
        (root / 'leaf.txt').write_bytes(b'test')
        subprocess.run([exe, root], cwd=tmp, check=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    parser.add_argument('--exports', type=Path, nargs='+')
    parser.add_argument('--out', type=Path)
    parser.add_argument('--io-controls', action='store_true',
                        help='Check UWP I/O imports and run trusted x86/x64 UwpIo controls')
    options = parser.parse_args()
    if bool(options.exports) != bool(options.out):
        parser.error('Supply both --exports and --out')
    if options.io_controls and not options.exports:
        parser.error('--io-controls requires --exports')
    if options.exports:
        evidence = inspect(options.exports, options.io_controls)
    for arch in ('x86', 'x64'):
        run(arch, options.sdk)
    if options.exports:
        options.out.write_text(json.dumps(evidence, indent=2) + '\n', encoding='utf8', newline='\n')
