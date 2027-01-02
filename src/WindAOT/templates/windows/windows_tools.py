"""Resolve one MSVC / Windows SDK environment, independent of the invoking shell."""
from pathlib import Path
import hashlib
import json
import os
import shutil
import subprocess
import zipfile
from xml.etree import ElementTree as ET


def require(ok, message):
    if not ok:
        raise ValueError(message)


def digest(file):
    with file.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def tool_arguments(parser):
    parser.add_argument('--kits', type=Path, default=Path(os.environ.get('ProgramFiles(x86)', r'C:\Program Files (x86)')),
                        help='Parent of Windows Kits, Windows Phone Kits, Microsoft SDKs and legacy VS installations')
    parser.add_argument('--sdk-root', type=Path, help='Exact SDK root, e.g. Windows Kits/10')
    parser.add_argument('--sdk-lib-root', type=Path, help='Separate matching UWP SDK Lib/<version> or SDK.CPP.<arch>/c')
    parser.add_argument('--vc-tools', type=Path, help='VC/Tools/MSVC/<version> or the legacy VC directory')
    parser.add_argument('--vclibs', type=Path, help='Matching Microsoft.VCLibs framework AppX (for inspection only)')


def vs_installations():
    locator = Path(os.environ.get('ProgramFiles(x86)', '')) / 'Microsoft Visual Studio/Installer/vswhere.exe'
    if not locator.is_file():
        return []
    data = subprocess.check_output([locator, '-all', '-products', '*', '-format', 'json', '-utf8'])
    return [Path(row['installationPath']) for row in json.loads(data.decode('utf-8-sig'))]


def family(vc):
    major, minor, *_ = map(int, vc.name.split('.'))
    require(major == 14, f'Unknown MSVC toolset {vc.name}')
    # VS 2022 continued v143 through MSVC 14.4x.
    return 'v143' if 30 <= minor < 50 else 'v14' + str(minor // 10)


class WindowsTools:
    def __init__(self, args, arch, model, sdk, toolset):
        self.arch, self.model, self.sdk = arch, model, sdk
        self.cpu = 'arm' if arch == 'arm32' else arch
        self.phone = model in ('phone80', 'phone81')
        self.modern = model == 'uwp'
        require(model in ('store', 'uwp', 'phone80', 'phone81'), f'Unknown package model {model}')
        require(self.cpu in ('x86', 'x64', 'arm', 'arm64'), f'Unknown CPU {arch}')
        kits = args.kits.resolve()
        self.kits = kits
        self.root = (args.sdk_root or (kits / ('Windows Phone Kits' if self.phone else 'Windows Kits') /
                                       ('10' if self.modern else sdk))).resolve()
        self.env = os.environ.copy()
        for key in ('INCLUDE', 'LIB', 'LIBPATH', 'CL', '_CL_', 'LINK', '_LINK_', 'CFLAGS', 'CXXFLAGS', 'LDFLAGS'):
            self.env.pop(key, None)
        tool_path = []
        for vs in vs_installations():
            cmake = vs / 'Common7/IDE/CommonExtensions/Microsoft/CMake'
            if (cmake / 'CMake/bin/cmake.exe').is_file() and (cmake / 'Ninja/ninja.exe').is_file():
                tool_path.extend([cmake / 'CMake/bin', cmake / 'Ninja'])
                break
        self.version = sdk
        if self.modern:
            vc = args.vc_tools
            if vc is None:
                choices = []
                if os.environ.get('VCToolsInstallDir'):
                    choices.append(Path(os.environ['VCToolsInstallDir']))
                for vs in vs_installations():
                    choices.extend(sorted((vs / 'VC/Tools/MSVC').glob('14.*'), reverse=True))
                vc = next((v for v in choices if (not toolset or family(v) == toolset)
                           and (v / 'bin/Hostx64' / self.cpu / 'cl.exe').is_file()
                           and (v / 'lib' / self.cpu / 'store/msvcrt.lib').is_file()), None)
            require(vc, f'Missing MSVC {toolset or ""} {self.cpu} Store tools. Supply --vc-tools.')
            vc = vc.resolve()
            self.toolset = family(vc)
            require(not toolset or toolset == self.toolset, f'Expected {toolset}, found {self.toolset}')
            self.bin = vc / 'bin/Hostx64' / self.cpu
            self.crt = vc / 'lib' / self.cpu / 'store'
            self.kit_bin = self.root / 'bin' / sdk / 'x64'
            if not self.kit_bin.exists() and int(sdk.split('.')[2]) < 15063:
                self.kit_bin = self.root / 'bin/x64'
            headers = self.root / 'Include' / sdk
            libs = (args.sdk_lib_root or (self.root / 'Lib' / sdk)).resolve()
            self.um = libs / 'um' / self.cpu
            self.ucrt = libs / 'ucrt' / self.cpu
            self.winmd = self.root / 'UnionMetadata' / sdk / 'Windows.winmd'
            if not self.winmd.exists() and int(sdk.split('.')[2]) < 15063:
                self.winmd = self.root / 'UnionMetadata/Windows.winmd'
            self.includes = [vc / 'include'] + [headers / d for d in ('ucrt', 'shared', 'um', 'winrt')]
            self.libs = [self.crt, self.ucrt, self.um, vc / 'lib' / self.cpu]
            self.platform = vc / 'lib/x86/store/references/platform.winmd'
            self.framework = kits / 'Microsoft SDKs/Windows Kits/10/ExtensionSDKs/Microsoft.VCLibs/14.0'
            self.dependency = self.framework / 'Appx/Retail' / self.cpu / f'Microsoft.VCLibs.{self.cpu}.14.00.appx'
            self.subsystem = '10.0'
            self.link = ['WindowsApp.lib']
            tool_path.insert(0, vc / 'bin/Hostx64/x64')
            for lib in (self.um / 'WindowsApp.lib', self.ucrt / 'ucrt.lib', self.crt / 'vcruntime.lib'):
                require(lib.is_file(), f'Missing {arch} Store library: {lib}')
        else:
            require(sdk in ('8.0', '8.1') and self.cpu != 'arm64' and not (self.phone and self.cpu == 'x64'),
                    'Invalid historical SDK or CPU.')
            require(not args.sdk_lib_root, 'Historical SDKs use their own fixed library layout.')
            old = sdk == '8.0'
            self.toolset = {'phone80': 'v110_wp80', 'phone81': 'v120_wp81'}.get(model, 'v110' if old else 'v120')
            require(not toolset or toolset == self.toolset, f'Expected {self.toolset} for {model} {sdk}.')
            self.subsystem = '6.2' if old else '6.3'
            vs = kits / ('Microsoft Visual Studio 11.0' if old else 'Microsoft Visual Studio 12.0')
            vc = (args.vc_tools or vs / 'VC').resolve()
            vs = vc.parent
            if model == 'phone80':
                vc = vc / 'WPSDK/WP80'
            subdir = {'x86': '', 'x64': 'amd64', 'arm': 'arm'}[self.cpu]
            self.bin = vc / 'bin' / ('x86_' + subdir if subdir else '')
            self.crt = vc / 'lib' / ('' if old else 'store') / subdir
            self.kit_bin = (kits / 'Windows Kits' / sdk if self.phone else self.root) / 'bin/x86'
            self.winmd = self.root / ('Windows MetaData' if model == 'phone80'
                                      else 'References/CommonConfiguration/Neutral') / 'Windows.winmd'
            self.ucrt = None
            if self.phone:
                dirs = ('', 'abi', 'mincore', 'minwin', 'wrl')
                self.um = self.root / 'lib' / self.cpu
                self.link = ['WindowsPhoneCore.lib', 'RuntimeObject.lib', 'PhoneAppModelHost.lib', 'ws2_32.lib']
            else:
                dirs = ('shared', 'um', 'winrt')
                self.um = self.root / 'Lib' / ('win8' if old else 'winv6.3') / 'um' / self.cpu
                self.link = ['kernel32.lib', 'ole32.lib', 'runtimeobject.lib']
            self.includes = [vc / 'include'] + [self.root / 'Include' / d for d in dirs]
            self.libs = [self.crt, self.um, vc / 'lib' / subdir]
            ext = ('WindowsPhoneApp' if self.phone else 'Windows') + '/v' + sdk
            release = '11' if old else '12'
            self.framework = kits / 'Microsoft SDKs' / ext / 'ExtensionSDKs/Microsoft.VCLibs' / (release + '.0')
            self.platform = self.crt / 'platform.winmd' if model == 'phone80' else (
                self.framework / 'References/CommonConfiguration/Neutral/platform.winmd')
            self.dependency = None if model == 'phone80' else (
                self.framework / 'Appx/Retail' / self.cpu /
                f'Microsoft.VCLibs.{self.cpu}.{release}.00{".Phone" if self.phone else ""}.appx')
            tool_path[:0] = [vc / 'bin', vs / 'Common7/IDE', kits / 'System', kits / 'Win/System']
        self.vc = vc
        if args.vclibs:
            require(model != 'phone80', 'Phone 8.0 does not consume an AppX dependency.')
            self.dependency = args.vclibs.resolve()
        for file in (self.bin / 'cl.exe', self.bin / 'link.exe', self.crt / 'msvcrt.lib',
                     self.crt / 'msvcprt.lib', self.um / self.link[0], self.winmd):
            require(file.is_file(), f'Missing {self.toolset} / {model} {arch} SDK input: {file}')
        self.env.update(
            PATH=os.pathsep.join([str(self.bin), str(self.kit_bin), *map(str, tool_path), os.environ['PATH']]),
            INCLUDE=os.pathsep.join(map(str, self.includes)), LIB=os.pathsep.join(map(str, self.libs)),
            VCToolsInstallDir=str(vc) + os.sep, WindowsSdkDir=str(self.root) + os.sep,
            WindowsSDKVersion=sdk + os.sep, VSCMD_ARG_TGT_ARCH=self.cpu)
        self.family = 'WINAPI_FAMILY_PHONE_APP' if self.phone else 'WINAPI_FAMILY_APP'

    def tool(self, exe):
        path = shutil.which(exe + '.exe', path=self.env['PATH'])
        require(path, f'Missing {exe}.exe')
        return path

    def framework_identity(self):
        if self.dependency is None:
            return None
        with zipfile.ZipFile(self.dependency) as z:
            root = ET.fromstring(z.read('AppxManifest.xml'))
            identity = root.find('{*}Identity').attrib
            require(identity['ProcessorArchitecture'].lower() == self.cpu, 'Mismatched VCLibs architecture.')
            return identity
