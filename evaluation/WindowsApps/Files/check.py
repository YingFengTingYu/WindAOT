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


def inspect(folders, output):
    report = summarize([], folders, [])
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
    output.write_text(json.dumps(report, indent=2) + '\n', encoding='utf8', newline='\n')
    print('PASS directory routes and imports in', len(folders), 'packages')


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
    options = parser.parse_args()
    if bool(options.exports) != bool(options.out):
        parser.error('Supply both --exports and --out')
    if options.exports:
        inspect(options.exports, options.out)
    for arch in ('x86', 'x64'):
        run(arch, options.sdk)
