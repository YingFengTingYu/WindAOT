"""Configure, build, inspect and package a single exported Windows application."""
import argparse
import json
import os
from pathlib import Path
import re
import shutil
import struct
import subprocess
import tempfile
from xml.etree import ElementTree as ET
import zlib
from package_windows import pack
from verify_windows import verify, verify_framework, library_symbols
from windows_tools import WindowsTools, digest, require, tool_arguments


def icons(directory, model):
    """Development tiles at the unqualified pixel sizes of the target schema."""
    directory.mkdir()
    sizes = dict(Logo=(150, 150), SmallLogo=(44, 44), StoreLogo=(50, 50), SplashScreen=(620, 300))
    if model == 'store':
        sizes['SmallLogo'] = (30, 30)
    elif model == 'phone80':
        sizes = dict(ApplicationIcon=(100, 100), SmallLogo=(159, 159), Logo=(336, 336))
    elif model == 'phone81':
        sizes.update(StoreLogo=(50, 50), SplashScreen=(480, 800))

    def chunk(tag, payload):
        return struct.pack('>I', len(payload)) + tag + payload + struct.pack('>I', zlib.crc32(tag + payload))

    for name, (width, height) in sizes.items():
        data = bytearray()
        scale = min(width, height)
        for row in range(height):
            data.append(0)
            y = (row - height / 2) / scale
            for col in range(width):
                x = (col - width / 2) / scale + .26*y
                bright = (abs(y) < .047 and -.29 < x < .30) or (
                    .098 < abs(y) < .195 and abs(x + y*.62) < .20)
                data.extend((111, 227, 211) if bright else (19, 39, 56))
        header = struct.pack('>IIBBBBB', width, height, 8, 2, 0, 0, 0)
        (directory / (name + '.png')).write_bytes(b'\x89PNG\r\n\x1a\n' + chunk(b'IHDR', header) +
                                                  chunk(b'IDAT', zlib.compress(data, 9)) + chunk(b'IEND', b''))


def inspect_manifest(root, tools, project):
    p = project['windowsPackage']
    exe = project['app'] + '.exe'
    if tools.model == 'phone80':
        path = root / 'WMAppManifest.xml'
        manifest = ET.parse(path).getroot()
        app = manifest.find('App')
        require(manifest.get('AppPlatformVersion') == '8.0' and app.get('RuntimeType') == 'Modern Native' and
                app.get('ProductID').strip('{}') == p['productId'] and app.get('Version') == p['version'] and
                app.find('Tasks/DefaultTask').get('ImagePath') == exe, 'Wrong native Phone 8.0 entry or identity')
        return path
    path = root / 'AppxManifest.xml'
    manifest = ET.parse(path).getroot()
    app = manifest.find('{*}Applications/{*}Application')
    identity = manifest.find('{*}Identity')
    require(identity.get('Name') == p['name'] and identity.get('ProcessorArchitecture') == tools.cpu and
            identity.get('Publisher') == p['publisher'] and identity.get('Version') == p['version'] and
            app.get('Executable') == exe and app.get('EntryPoint') == p['entryPoint'], 'Mismatched AppX identity or entry')
    if 'productId' in p:
        require(manifest.find('{*}PhoneIdentity').get('PhoneProductId') == p['productId'], 'Wrong PhoneIdentity')
    deps = manifest.find('{*}Dependencies')
    crt = deps.find('{*}PackageDependency')
    require(crt.get('Name') == p['crt'] and crt.get('MinVersion') == p['crtMinimum'], 'Mismatched VCLibs dependency')
    if tools.modern:
        family = deps.find('{*}TargetDeviceFamily')
        require(family.get('Name') == project['targetProfile']['deviceFamily'] and
                family.get('MinVersion') == p['minimum'] and family.get('MaxVersionTested') == tools.sdk,
                'Mismatched UWP device family or OS version')
    else:
        require(manifest.findtext('{*}Prerequisites/{*}OSMinVersion') == p['minimum'] and
                manifest.findtext('{*}Prerequisites/{*}OSMaxVersionTested') == p['minimum'], 'Wrong 8.x prerequisites')
    return path


def sdk_imports(requests, tools):
    # Only map a documented DLL to its own family of API-set contracts.
    # A matching function name alone is insufficient to resolve an import.
    families = {
        'kernel32.dll': ('api-ms-win-core-',),
        'combase.dll': ('api-ms-win-core-com-', 'api-ms-win-core-winrt-'),
        'ole32.dll': ('api-ms-win-core-com-', 'api-ms-win-core-coml2-'),
        'uiautomationcore.dll': ('ext-ms-win-uiacore-',),
    } if tools.modern else {}
    candidates = {}
    for module, entry, spelling in requests:
        require(re.fullmatch(r'[a-z0-9_.-]+', module) and re.fullmatch(r'[a-zA-Z_]\w*', entry, re.ASCII)
                and spelling in ('exact', 'A', 'W'), 'Invalid Windows import request')
        for name in ([entry] if spelling == 'exact' else [entry, entry + spelling]):
            candidates.setdefault(name, set()).add(module)
    choices = {}
    if candidates:
        for lib in tools.link:
            for dll, name, raw in library_symbols(tools.um / lib, tools.arch, code=True):
                if name not in candidates or not re.fullmatch('[a-zA-Z0-9_@]+', raw):
                    continue
                for module in candidates[name]:
                    requested = module if module.endswith('.dll') else module + '.dll'
                    if requested == dll or dll.startswith(families.get(requested, ())):
                        choices.setdefault((module, name), set()).add((requested != dll, dll, raw))
    symbols = {}
    for key, alternatives in choices.items():
        exact = [item for item in alternatives if not item[0]]
        selected = exact or list(alternatives)
        require(len(selected) == 1, f'Ambiguous import in the selected Windows SDK: {key}')
        symbols[key] = selected[0][2]
    return symbols


def emit_imports(root, out, tools):
    # The CLR-style lazy P/Invoke path also occurs inside CsWinRT. A loader
    # for the package graph cannot open API-set contracts by filename. Bind
    # exact module+export pairs present in the target SDK and retain normal
    # PE imports so both the loader and the post-link audit can check them.
    requests = (root / 'generated/windows-imports.tsv').read_text(encoding='utf8').splitlines()
    symbols = sdk_imports((line.split('\t') for line in requests), tools)
    declarations = ['#include <string.h>']
    body = ['extern "C" void* windaot_windows_import(const char* moduleName, const char* entryPoint)', '{']
    for index, ((dll, name), raw) in enumerate(sorted(symbols.items())):
        alias = f'wind_import_{index}'
        decorated = ('_' if tools.arch == 'x86' else '') + alias
        declarations += [f'extern "C" void __cdecl {alias}();',
                         f'#pragma comment(linker, "/alternatename:{decorated}={raw}")']
        body += [f'    if (!_stricmp(moduleName, "{dll}") && !strcmp(entryPoint, "{name}"))',
                 f'        return reinterpret_cast<void*>(&{alias});']
    body += ['    return nullptr;', '}']
    result = '\n'.join(declarations + body) + '\n'
    path = out / 'WindowsImports.cpp'
    if not path.exists() or path.read_bytes() != result.encode('ascii'):
        path.write_bytes(result.encode('ascii'))
    return [f'{dll}!{name}' for dll, name in sorted(symbols)]


def build(args):
    root = Path(__file__).resolve().parents[1]
    project = json.loads((root / 'windaot.json').read_bytes())
    target = project['targetProfile']
    arch = project['target']
    tools = WindowsTools(args, arch, target['appModel'], target['windowsSdk'], target['windowsToolset'])
    require(project['platform'] == 'windows' and project['runtimePack']['rid'] == 'win-' + tools.cpu,
            'Runtime pack and package target do not agree')
    manifest = inspect_manifest(root, tools, project)
    managed = project['windowsPackage'].get('project')
    if managed:
        require(tools.modern and managed['rid'] == 'win-' + tools.cpu, 'Wrong UWP project target')
        require(not args.direct3d, 'A project-owned CoreWindow must provide its own graphics surface')
    winmd = project['windowsPackage'].get('winmdSha256')
    require(not winmd or winmd == digest(tools.winmd), 'Use the same Windows.winmd for conversion and compilation')
    out = (args.build_dir or root / ('build-' + arch)).resolve()
    out.mkdir(exist_ok=True, parents=True)
    system = 'WindowsPhone' if tools.phone else 'WindowsStore'
    version = '10.0' if tools.modern else tools.sdk
    direct3d = args.direct3d or tools.model == 'phone80'
    options = [
        '-DCMAKE_SYSTEM_NAME=' + system, '-DCMAKE_SYSTEM_VERSION=' + version,
        '-DCMAKE_BUILD_TYPE=Release', '-DWINDAOT_SYMBOLS=strip', '-DWIND_WINDOWS_CRT=' + str(tools.crt),
        '-DWIND_TOOLSET=' + tools.toolset, '-DWIND_SDK_VERSION=' + tools.sdk, '-DWIND_TARGET_ARCH=' + arch,
        '-DWIND_DIAGNOSTICS=' + ('ON' if args.diagnostics else 'OFF'),
        '-DWIND_MANAGED_VIEW=' + ('ON' if managed else 'OFF'),
        '-DWIND_DIRECT3D=' + ('ON' if direct3d else 'OFF')]
    if direct3d:
        fxc = tools.kit_bin / 'fxc.exe'
        require(fxc.is_file(), f'Direct3D requires the selected SDK shader compiler: {fxc}')
        options.append('-DWIND_FXC:FILEPATH=' + str(fxc))
    compiler = tools.bin / 'cl.exe'
    if not tools.modern:
        options += ['-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY', '-DCMAKE_LINKER=' + str(tools.bin / 'link.exe'),
                    '-DCMAKE_AR=' + str(tools.bin / 'lib.exe')]
        if arch == 'arm32':
            # LLVM's Windows ARM32 backend cannot lower C++ cleanupret.
            # Use cl for code generation only, without changing SDK or CRT.
            require(args.arm_compiler and args.arm_compiler.is_file(), 'Supply --arm-compiler <v143 Hostx64/arm/cl.exe>')
            compiler = args.arm_compiler.resolve()
        else:
            clang = args.clang or shutil.which('clang-cl.exe')
            require(clang, 'The 8.x CRT needs a C++11 frontend. Supply --clang <path to clang-cl.exe>.')
            compiler = Path(clang).resolve()
            triple = {'x86': 'i686', 'x64': 'x86_64'}[arch] + '-pc-windows-msvc'
            msc = '17.00' if tools.sdk == '8.0' else '18.00'
            for lang in ('C', 'CXX'):
                options += [f'-DCMAKE_{lang}_COMPILER_TARGET={triple}',
                            f'-DCMAKE_{lang}_FLAGS_INIT=-fms-compatibility-version={msc}']
    for lang in ('C', 'CXX'):
        options.append(f'-DCMAKE_{lang}_COMPILER={compiler}')

    using_clang = not tools.modern and arch != 'arm32'
    banner = subprocess.run([compiler, *(['--version'] if using_clang else [])],
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT, env=tools.env).stdout
    version = re.search(rb'clang version (\d+\.\d+\.\d+)' if using_clang else rb'\b(19\.\d+\.\d+)', banner)
    require(version, f'Unrecognized C++ compiler: {compiler.name}')
    frontend = ('clang-cl ' if using_clang else 'cl ') + version[1].decode('ascii')
    info = dict(arch=arch, model=tools.model, sdk=tools.sdk, toolset=tools.toolset, frontend=frontend,
                compiler=digest(compiler), linker=digest(tools.bin / 'link.exe'), winmd=digest(tools.winmd),
                crt=digest(tools.crt / 'msvcrt.lib'), manifest=digest(manifest),
                framework=project['runtimePack']['rid'], runtimePack=project['runtimePack'],
                bindings=digest(root / 'WindowsBindings.cpp'), target=target, executed=False)
    fingerprint = out / 'toolchain.json'
    if fingerprint.exists():
        require(json.loads(fingerprint.read_bytes()) == info, 'Toolchain or target changed. Use a new --build-dir.')
    elif (out / 'CMakeCache.txt').exists():
        raise ValueError('Use a fresh build directory for a packaged Windows application.')
    fingerprint.write_text(json.dumps(info, indent=2) + '\n', encoding='utf8')
    if direct3d:
        info['fxcSha256'] = digest(fxc)
    info['linkedImports'] = emit_imports(root, out, tools)
    cmake = tools.tool('cmake')
    subprocess.run([cmake, '-S', root, '-B', out, '-G', 'Ninja', *options], check=True, env=tools.env)
    subprocess.run([cmake, '--build', out, '--target', 'app', '--parallel', str(args.jobs)], check=True, env=tools.env)
    exe = out / 'bin' / (project['app'] + '.exe')
    info['image'] = verify(tools, exe, args.api_list)
    if tools.dependency:
        require(tools.dependency.is_file(), 'Supply --vclibs with the matching signed VCLibs framework AppX')
        fx = tools.framework_identity()
        pkg = project['windowsPackage']
        dependency = ET.parse(manifest).find('{*}Dependencies/{*}PackageDependency')
        require(fx['Name'] == pkg['crt'] and fx['Publisher'] == dependency.get('Publisher') and
                tuple(map(int, fx['Version'].split('.'))) >= tuple(map(int, pkg['crtMinimum'].split('.'))),
                'Unexpected VCLibs identity or framework version')
        verify_framework(tools, info['image']['imports'])
        info['vclibs'] = dict(identity=fx, sha256=digest(tools.dependency))
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        layout = Path(tmp) / 'layout'
        shutil.copytree(root / 'runfiles', layout)
        for asset in layout.rglob('*'):
            require(asset.suffix.lower() not in ('.exe', '.dll', '.winmd', '.sys', '.ocx'),
                    f'Additional binaries require a separate package audit: {asset.name}')
        resources = None
        if managed:
            for relative, sha256 in managed['payload'].items():
                path = (layout / relative).resolve()
                require(path.is_relative_to(layout.resolve()) and digest(path) == sha256, f'Changed project payload: {relative}')
            for relative, sha256 in managed.get('resources', {}).items():
                resources = Path(tmp) / 'strings'
                origin = root / 'uwp-resources'
                path = (origin / relative).resolve()
                require(path.is_relative_to(origin.resolve()) and path.suffix.lower() == '.resw' and
                        digest(path) == sha256, f'Changed project resource: {relative}')
                dest = resources / path.relative_to(origin.resolve())
                dest.parent.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(path, dest)
        else:
            icons(layout / 'Assets', tools.model)
        shutil.copyfile(manifest, layout / manifest.name)
        shutil.copyfile(exe, layout / exe.name)
        indexed = bool(managed and any(p.lower() == 'resources.pri' for p in managed['payload']))
        package = pack(tools, layout, out / (project['app'] + '-' + tools.cpu), indexed=indexed, resources=resources)
    info.update(package=package.name, sha256=digest(package), diagnostics=args.diagnostics, direct3d=direct3d)
    (out / 'package.json').write_text(json.dumps(info, indent=2) + '\n', encoding='utf8')
    print(f'Packaged {package} (unsigned). Static checks passed. Device execution is separate.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    tool_arguments(parser)
    parser.add_argument('--jobs', type=int, default=2)
    parser.add_argument('--build-dir', type=Path)
    parser.add_argument('--clang', type=Path, help='C++11 frontend for historical x86/x64 targets')
    parser.add_argument('--arm-compiler', type=Path, help='Microsoft ARM32 cl.exe for historical ARM targets')
    parser.add_argument('--diagnostics', action='store_true', help='Capture stdout, stderr and Main result in LocalState')
    parser.add_argument('--direct3d', action='store_true', help='Create a Direct3D surface at activation')
    parser.add_argument('--api-list', type=Path, help='Matching Windows App Certification Kit SupportedAPIs XML')
    try:
        build(parser.parse_args())
    except (ValueError, OSError, subprocess.CalledProcessError) as ex:
        parser.exit(1, f'Windows package build failed: {ex}\n')
