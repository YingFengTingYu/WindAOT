"""Exercise the AppX's compiled BCL and PAL objects with a desktop test entry.

Use only with freshly built, trusted probes. This is a separate executable.
It neither registers nor activates an AppX, and has no package capabilities.
"""
import argparse
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1] / 'src/WindAOT/templates/windows'))
from windows_tools import WindowsTools, digest, require, tool_arguments
from verify_windows import verify, verify_framework


def run(args):
    base = args.export.resolve()
    project = json.loads((base / 'windaot.json').read_bytes())
    arch = project['target']
    target = project['targetProfile']
    require(arch in ('x86', 'x64') and target['appModel'] in ('uwp', 'store'),
            'The desktop control only runs x86/x64 PC projects.')
    tools = WindowsTools(args, arch, target['appModel'], target['windowsSdk'], target['windowsToolset'])
    build = base / ('build-' + arch)
    receipt = json.loads((build / 'package.json').read_bytes())
    package = build / receipt['package']
    exe = build / 'bin' / (project['app'] + '.exe')
    image = verify(tools, exe, args.api_list)
    verify_framework(tools, image['imports'])
    require(receipt['sha256'] == digest(package) and receipt['image'] == image and
            receipt['vclibs']['sha256'] == digest(tools.dependency), 'Package or image changed after audit.')
    native = build / 'native/runtime'
    objects = sorted(p for p in (native / 'CMakeFiles/program.dir').rglob('*.obj')
                     if p.name != 'WindowsHost.cpp.obj')
    require(any(p.name == 'generated.cpp.obj' for p in objects), 'Missing generated objects.')
    archives = sorted(native.glob('dn2cpp_*.lib'))
    with tempfile.TemporaryDirectory(prefix='windaot-control-') as work:
        root = Path(work)
        # Avoid loading binaries from the caller's directory. Extract only
        # the CRT payload of the selected, already checked framework.
        shutil.copytree(base / 'runfiles', root, dirs_exist_ok=True)
        with zipfile.ZipFile(tools.dependency) as dep:
            for name in dep.namelist():
                if Path(name).name == name and name.lower().endswith('.dll'):
                    (root / name).write_bytes(dep.read(name))
        subprocess.run([tools.bin / 'cl.exe', '/nologo', '/c', '/O2', '/MD', '/EHsc',
                        HERE / 'ConsoleHost.cpp'], cwd=root, env=tools.env, check=True)
        host = root / 'control.exe'
        subprocess.run([tools.bin / 'link.exe', '/nologo', '/subsystem:console', '/opt:ref', '/opt:icf',
                        '/out:control.exe', 'ConsoleHost.obj', *objects, *archives, *tools.link],
                       cwd=root, env=tools.env, check=True)
        print(f'Unpackaged {arch} control for {receipt["sha256"]}', flush=True)
        result = subprocess.run([host, *args.argument], cwd=root, timeout=args.timeout)
        expected = getattr(args, 'expected_exit_code', 0)
        if result.returncode != expected:
            result.check_returncode()
            raise ValueError(f'Control exited with {result.returncode}, expected {expected}.')
        print(f'PASS control exit code {result.returncode}', flush=True)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('export', type=Path)
    parser.add_argument('--argument', action='append', default=[])
    parser.add_argument('--timeout', type=int, default=120)
    parser.add_argument('--expected-exit-code', type=int, default=0, choices=range(256), metavar='0..255',
                        help='Require an explicit success marker for probes without stdout')
    parser.add_argument('--api-list', type=Path)
    tool_arguments(parser)
    run(parser.parse_args())
