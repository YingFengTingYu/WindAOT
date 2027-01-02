"""Validate trusted UWP system chain packages and re-run available desktop controls."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from types import SimpleNamespace
from zipfile import ZipFile

APPS = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(APPS / 'Capabilities'))
sys.path.insert(0, str(APPS))
import sdk
from evidence import image_record, load
from windows_tools import WindowsTools, digest, require


def layout_source(folder):
    header = (folder / 'generated/generated.h').read_text('utf-8')
    source = ['#define CERT_CHAIN_PARA_HAS_EXTRA_FIELDS', '#include <windows.h>', '#include <wincrypt.h>',
              '#include <stdint.h>', '#include <stddef.h>']
    # Take the actual emitted declarations. Check the portions used by
    # ChainPal rather than requiring all future SDK suffixes in this BCL.
    for name in ('CTL_USAGE', 'CERT_USAGE_MATCH', 'CERT_CHAIN_ENGINE_CONFIG', 'CERT_CHAIN_PARA',
                 'CERT_CHAIN_POLICY_PARA', 'CERT_CHAIN_POLICY_STATUS'):
        pattern = rf'^struct (t_(?:m\d+_)?Interop_Crypt32_{name})\n{{\n([^}}]+)}};'
        match = re.search(pattern, header, re.M)
        require(match, f'Missing {name} in generated header')
        emitted = match[1]
        source.append(match[0])
        for field in re.findall(r' f_(\w+);', match[2]):
            if name == 'CERT_CHAIN_PARA' and field in ('pStrongSignPara', 'dwStrongSignFlags'):
                continue
            source.append(f'static_assert(offsetof({emitted}, f_{field}) == offsetof({name}, {field}));')
            source.append(f'static_assert(sizeof({emitted}::f_{field}) == sizeof({name}::{field}));')
        if name == 'CERT_CHAIN_ENGINE_CONFIG':
            source.append(f'static_assert(sizeof({emitted}) == offsetof({name}, dwExclusiveFlags));')
        elif name == 'CERT_CHAIN_PARA':
            source.append(f'static_assert(sizeof({emitted}) >= offsetof({name}, pStrongSignPara));')
        else:
            source.append(f'static_assert(sizeof({emitted}) == sizeof({name}));')
    return '\n'.join(source) + '\n'


def probe(tools, args, selected, source):
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        (root / 'layout.cpp').write_text(source, encoding='utf-8')
        subprocess.run([tools.bin / 'cl.exe', '/nologo', '/std:c++17', '/c', '/MD',
                        '/DWINAPI_FAMILY=WINAPI_FAMILY_APP', '/DWIN32_LEAN_AND_MEAN', 'layout.cpp'],
                       cwd=root, env=tools.env, check=True)
        require(int.from_bytes((root / 'layout.obj').read_bytes()[:2], 'little') == sdk.MACHINES[tools.arch],
                'Wrong layout target')
    # Include a known library/allowlist match with no application declaration.
    sdk.SYMBOLS = sorted({'CloseHandle', 'CreateFile2', 'CryptAcquireContextW'} | {s for _, s in selected})
    inputs, states, _ = sdk.inspect(tools, args)
    windows_app = tools.um / 'WindowsApp.lib'
    library = {(dll, name) for dll, name, _ in sdk.library_symbols(windows_app, tools.arch, code=True)}
    require(selected <= library, 'Missing exact WindowsApp.lib module and export')
    allowed, whole = sdk.rules(sdk.api_list(tools, args.wack), False)
    for dll, name in selected:
        require(states[name][:2] == 'HL', f'Unexposed app API: {name}')
        if inputs['apiList']:
            require((dll, name) in allowed or dll in whole, f'Unlisted import: {dll}!{name}')
    require(states['CryptAcquireContextW'] in ('-LA', '-L?'), 'Header exclusion control changed')
    return dict(sdk=tools.sdk, compiler=inputs['compiler'], winmd=inputs['winmd'],
                windowsAppSha256=digest(windows_app), apiList=inputs['apiList'],
                apiListSha256=inputs['apiListSha256'], prefixLayout=True, symbols=states)


def run_control(cmd):
    completed = subprocess.run(cmd, stdout=subprocess.PIPE, stderr=subprocess.STDOUT, timeout=120)
    print(completed.stdout.decode(errors='replace'), flush=True)
    completed.check_returncode()
    lines = [line.decode() for line in completed.stdout.splitlines() if line.startswith(b'PASS ')
             and not line.startswith(b'PASS control exit code ')]
    require(len(lines) == 29 and lines[-1] == 'PASS SystemChain 28' and len(set(lines)) == len(lines),
            'Missing chain checks')
    return lines


def check(args, folder, baseline):
    project = load(folder / 'windaot.json')
    row = image_record(folder, False)
    arch = row['arch']
    require(row['model'] == 'uwp' and arch in ('x64', 'x86', 'arm32', 'arm64') and project['app'] == 'SystemChain'
            and row['inputSha256'].lower() == digest(args.il), 'Wrong managed input or target')
    policy = row['cryptoPolicy'] = project['cryptoPolicy']
    require(policy['chainPal'] == 'framework' and policy['sslStreamPal'] == policy['nativeTls'] == 'disabled',
            'Expected a system chain with TLS disabled')
    build = folder / ('build-' + arch)
    receipt = load(build / 'package.json')
    imports = receipt['image']['imports']
    symbols = {s for entries in imports.values() for s in entries}
    require({'CertCreateCertificateChainEngine', 'CertFreeCertificateChainEngine', 'CertGetCertificateChain',
             'CertFreeCertificateChain', 'CertVerifyCertificateChainPolicy'} <= set(imports['crypt32.dll']),
            'Missing native chain lifecycle')
    require(not {'secur32.dll', 'sspicli.dll', 'schannel.dll'} & imports.keys()
            and not {'CryptAcquireContextW', 'ImpersonateLoggedOnUser', 'RevertToSelf'} & symbols,
            'Unexpected desktop security import')
    selected = {(dll, name) for dll, names in imports.items() for name in names
                if dll in ('crypt32.dll', 'ncrypt.dll', 'bcrypt.dll', 'advapi32.dll')}
    row['selectedImports'] = sorted(f'{dll}!{name}' for dll, name in selected)
    selected_libraries = receipt['image']['libraries']
    arm = arch == 'arm32'
    opts = SimpleNamespace(kits=args.kits, sdk_root=args.arm_sdk_root if arm else None,
                           sdk_lib_root=args.arm_sdk_lib_root if arm else None,
                           vc_tools=args.arm_vc if arm else None, vclibs=None)
    tools = WindowsTools(opts, arch, 'uwp', row['sdk'], None)
    target = row['sdkCheck'] = probe(tools, args, selected, layout_source(folder))
    require(target['apiListSha256'] == row.get('apiListSha256') and target['winmd'] == row['winmd']
            and target['compiler'] == row['compiler']
            and target['windowsAppSha256'] == selected_libraries['WindowsApp.lib']['sha256'],
            'Different SDK and package inputs')
    with ZipFile(build / receipt['package']) as archive:
        files = sorted(entry for entry in archive.namelist() if entry.startswith('fixtures/'))
        expected = sorted('fixtures/' + path.name for path in (args.il.parent / 'fixtures').glob('*.der'))
        require(files and files == expected, 'Expected only the selected DER fixtures')
        for name in files:
            require(archive.read(name) == (folder / 'runfiles' / name).read_bytes() == (args.il.parent / name).read_bytes(),
                    f'Different fixture: {name}')
    row['desktopExit'] = None
    if arch in ('x86', 'x64'):
        native = run_control([sys.executable, '-B', APPS / 'console_host.py', folder])
        require(native == baseline, 'Managed and native checks differ')
        row['desktopExit'] = 0
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('exports', type=Path, nargs='+')
    parser.add_argument('--il', type=Path, required=True)
    parser.add_argument('--out', type=Path, required=True)
    parser.add_argument('--arm-vc', type=Path)
    parser.add_argument('--arm-sdk-root', type=Path)
    parser.add_argument('--arm-sdk-lib-root', type=Path)
    args = parser.parse_args()
    args.kits = Path(os.environ['ProgramFiles(x86)'])
    args.wack = args.kits / 'Windows Kits/10/App Certification Kit'
    checks = run_control(['dotnet', args.il])
    packages = [check(args, folder.resolve(), checks) for folder in args.exports]
    require(len(set(row['arch'] for row in packages)) == len(packages), 'Duplicate target')
    result = dict(inputSha256=digest(args.il), jitExit=0, checks=checks, packages=packages)
    args.out.write_text(json.dumps(result, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
