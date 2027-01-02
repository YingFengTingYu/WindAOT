"""Compile app-partition probes, read target COFF libraries, WACK rules and WinMD.

Run on Windows with the same kits as windows/build.py. No binary is run or installed.
"""
import argparse
from functools import cache
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
from types import SimpleNamespace
from xml.etree import ElementTree as ET

HERE = Path(__file__).resolve().parent
TEMPLATES = HERE.parents[2] / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(TEMPLATES))
from verify_windows import MACHINES, library_symbols, verify_framework
from windows_tools import WindowsTools, digest, require


SYMBOLS = """
CreateFileW CreateFile2 CreateFileFromAppW CloseHandle GetFileAttributesExW GetFileInformationByHandleEx
SetFileInformationByHandle GetFinalPathNameByHandleW GetFullPathNameW GetLongPathNameW ReadFile WriteFile
CreateDirectoryW DeleteFileW FindFirstFileExW FindNextFileW FindClose ReadDirectoryChangesW
GetOverlappedResult GetOverlappedResultEx CancelIoEx CancelSynchronousIo DeviceIoControl SetFileCompletionNotificationModes
CreateThreadpoolIo StartThreadpoolIo CancelThreadpoolIo CloseThreadpoolIo BindIoCompletionCallback
CreateFileMappingW MapViewOfFile CreateFileMappingFromApp OpenFileMappingFromApp MapViewOfFileFromApp
FlushViewOfFile UnmapViewOfFile GetSystemInfo GlobalMemoryStatusEx VirtualQuery VirtualAlloc VirtualAllocFromApp
DuplicateHandle _sopen_s _wsopen_s _wunlink _get_osfhandle _open_osfhandle _chsize_s _filelengthi64
CreateThread OpenThread Sleep SleepEx CreateEventExW CreateMutexExW CreateSemaphoreExW
WaitForSingleObjectEx WaitForMultipleObjectsEx WaitOnAddress WakeByAddressSingle WakeByAddressAll
InitializeCriticalSectionEx AcquireSRWLockExclusive ReleaseSRWLockExclusive InitOnceExecuteOnce FlushProcessWriteBuffers
SleepConditionVariableSRW WakeAllConditionVariable
CoGetApartmentType CoWaitForMultipleHandles CoWaitForMultipleObjects
CreateProcessW GetCurrentProcess GetCurrentProcessId GetProcessTimes GetNativeSystemInfo
GetEnvironmentVariableW SetEnvironmentVariableW ExpandEnvironmentStringsW GetModuleFileNameW
GetCurrentDirectoryW SetCurrentDirectoryW RegOpenKeyExW RegQueryValueExW GetStdHandle
GetSystemTimeAsFileTime GetSystemTimePreciseAsFileTime QueryPerformanceCounter QueryPerformanceFrequency
GetTickCount64 QueryUnbiasedInterruptTime GetDynamicTimeZoneInformation GetTimeZoneInformationForYear EnumDynamicTimeZoneInformation
GetLocaleInfoEx GetUserDefaultLocaleName GetUserPreferredUILanguages CompareStringEx LCMapStringEx
GetACP GetCPInfo GetCPInfoExW IsValidCodePage MultiByteToWideChar WideCharToMultiByte
LoadLibraryExW LoadPackagedLibrary GetProcAddress FreeLibrary RtlCaptureStackBackTrace RtlLookupFunctionEntry
WSAStartup WSACleanup socket WSASocketW WSAIoctl bind closesocket getsockname getsockopt ioctlsocket
connect send WSARecv WSASend
recv recvfrom select sendto setsockopt shutdown gethostname GetAddrInfoW getaddrinfo FreeAddrInfoExW
FreeAddrInfoW GetAddrInfoExCancel GetAddrInfoExW GetNameInfoW ConvertInterfaceNameToLuidW
ConvertInterfaceLuidToIndex if_nametoindex DnsQueryEx DnsCancelQuery DnsFree WinHttpOpen WinHttpSendRequest
BCryptOpenAlgorithmProvider BCryptGenRandom BCryptCreateHash BCryptHashData BCryptFinishHash BCryptHash rand_s
CertOpenStore CertCreateCertificateContext CertGetCertificateChain CertVerifyCertificateChainPolicy
CryptQueryObject CryptAcquireCertificatePrivateKey NCryptImportKey AcquireCredentialsHandleW InitializeSecurityContextW
ImpersonateLoggedOnUser RevertToSelf CryptAcquireContextW CryptReleaseContext CryptProtectMemory CryptUnprotectMemory
OpenProcessToken OpenThreadToken GetTokenInformation GetCurrentThread
CertCreateCertificateChainEngine CertFreeCertificateChainEngine CertGetNameStringW CertGetEnhancedKeyUsage
NCryptExportKey NCryptOpenStorageProvider NCryptFreeObject CryptFindOIDInfo
GetTimeZoneInformation GetSystemDefaultLocaleName GetUserDefaultLCID GetNLSVersionEx ResolveLocaleName
GetDateFormatEx GetTimeFormatEx EnumSystemLocalesEx EnumDateFormatsExEx EnumTimeFormatsEx
GetFileSizeEx FlushFileBuffers VirtualFree VirtualProtect VirtualProtectFromApp
CreateTimerQueueTimer CreateThreadpoolTimer CreateThreadpoolWait SetThreadpoolWait SetThreadpoolTimer
""".split()
HEADERS = """windows.h stdlib.h io.h objbase.h fileapifromapp.h winsock2.h ws2tcpip.h iphlpapi.h netioapi.h winhttp.h
windns.h bcrypt.h ncrypt.h wincrypt.h dpapi.h securitybaseapi.h sspi.h""".split()


def declarations(tools, args, work):
    # __if_exists tests a declaration after preprocessing. Include only headers
    # in the target toolchain. Missing headers are recorded separately.
    headers = [h for h in HEADERS if any((root / h).is_file() for root in tools.includes)]
    source = work / 'probe.cpp'
    obj = work / 'probe.obj'
    source.write_text('\n'.join([f'#include <{header}>' for header in headers] + [
        '#define CHECK(x) __if_exists(x) { extern "C" { char wa_##x[sizeof(&::x) + sizeof(#x) + 10] = "@WAAPI:" #x "@"; } }',
        'CHECK(wa_never_defined)',
        *(f'CHECK({name})' for name in SYMBOLS), '']), encoding='ascii')
    options = ['/nologo', '/c', '/Od', '/MD', '/EHsc', '/DWINAPI_FAMILY=' + tools.family,
               '/DWIN32_LEAN_AND_MEAN', '/DNOMINMAX', '/D_CRT_RAND_S', '/DSECURITY_WIN32']
    if tools.modern:
        compiler = tools.bin / 'cl.exe'
    else:
        msc = '1700' if tools.sdk == '8.0' else '1800'
        if tools.arch == 'arm32':
            compiler = args.arm_vc / 'bin/Hostx64/arm/cl.exe'
        else:
            compiler = args.clang
            triple = 'i686' if tools.arch == 'x86' else 'x86_64'
            options += ['--target=' + triple + '-pc-windows-msvc', '-fms-compatibility-version=19.00',
                        '-U_MSC_VER', '-D_MSC_VER=' + msc]
        options += ['/DDN2CPP_LEGACY_WINDOWS', '/DWIND_CRT_VERSION=' + msc,
                    '/D_HAS_CHAR16_T_LANGUAGE_SUPPORT=1', '/FI' + str(TEMPLATES / 'Legacy.h')]
    if tools.phone:
        options += ['/DPSAPI_VERSION=2', '/D_UITHREADCTXT_SUPPORT=0']
    subprocess.run([compiler.resolve(), *options, source, '/Fo' + str(obj)],
                   cwd=work, env=tools.env, check=True)
    data = obj.read_bytes()
    require(int.from_bytes(data[:2], 'little') == MACHINES[tools.arch], 'Wrong probe CPU')
    seen = set(re.findall(r'@WAAPI:(\w+)@', data.decode('latin1')))
    require({'CreateFile2', 'CloseHandle'} <= seen <= set(SYMBOLS), 'Declaration control failed')
    return seen, [header for header in HEADERS if header not in headers], digest(compiler)


@cache
def metadata(path):
    data = subprocess.check_output(['pwsh', '-NoProfile', '-File', HERE / 'winmd.ps1', '-Winmd', path])
    result = json.loads(data)
    require(result['Windows.Storage.StorageFile.OpenAsync'], f'Wrong WinMD: {path}')
    return result


@cache
def rules(path, phone):
    allowed, whole = set(), set()
    if path:
        xml = ET.parse(path)
        if phone:
            for lib in xml.findall('./PublicAPI/Library'):
                module = lib.get('Name').lower()
                if lib.get('AcceptAll') == 'true':
                    whole.add(module)
                allowed.update((module, e.get('Name')) for e in lib.findall('Export'))
        else:
            allowed.update((e.get('ModuleName').lower(), e.get('Name')) for e in xml.iter('API'))
        require(allowed, f'Empty or incorrect API list: {path}')
    return allowed, whole


def api_list(tools, wack):
    if tools.model == 'phone80':
        return tools.kits / 'Microsoft SDKs/Windows Phone/v8.0/Tools/Marketplace/AllowList.xml'
    if tools.model == 'phone81':
        return wack / 'AllowList81.xml'
    if tools.model == 'store':
        return wack / f'SupportedAPIsXML-{tools.subsystem}.0.xml'
    if tools.cpu in ('x86', 'x64'):
        return wack / f'SupportedAPIs-{tools.cpu}.xml'
    return None


def inspect(tools, args):
    with tempfile.TemporaryDirectory() as temp:
        seen, omitted, compiler = declarations(tools, args, Path(temp))
    libraries = [tools.um / name for name in tools.link]
    if tools.modern:
        libraries.append(tools.ucrt / 'ucrt.lib')
    elif tools.model == 'store' and (tools.um / 'synchronization.lib').is_file():
        libraries.append(tools.um / 'synchronization.lib')
    libraries.append(tools.crt / 'msvcrt.lib')
    # Other SDK libraries are useful evidence even when the package build
    # doesn't select them. Keep their symbols separate in the report.
    extra = [tools.um / name for name in ('advapi32.lib', 'ws2_32.lib', 'iphlpapi.lib', 'dnsapi.lib', 'winhttp.lib', 'crypt32.lib',
                                          'secur32.lib', 'ncrypt.lib', 'bcrypt.lib')
             if not tools.modern and (tools.um / name) not in libraries and (tools.um / name).is_file()]
    imports = {name: set() for name in SYMBOLS}
    auxiliary = {}
    crt = {}
    path = api_list(tools, args.wack)
    allowed, whole = rules(path, tools.phone)
    for library in libraries + extra:
        for dll, name, _ in library_symbols(library, tools.arch, code=True):
            if name not in imports:
                continue
            if library in extra:
                accepted = (dll, name) in allowed or dll in whole
                auxiliary.setdefault(library.name, []).append(f'{dll}!{name} ' + ('A' if accepted else '-'))
            else:
                imports[name].add(dll)
                if library.parent == tools.crt and dll.startswith('msvcr'):
                    crt.setdefault(dll, set()).add(name)
    vclibs = None
    if not tools.modern and tools.dependency:
        require(any('rand_s' in names for names in crt.values()), 'CRT control failed')
        verify_framework(tools, crt)
        vclibs = digest(tools.dependency)
    listed = {export for _, export in allowed}
    states = {}
    for name, dlls in imports.items():
        # H = declaration. L = selected import library. A = exact module
        # and export (or public AcceptAll). n = name only. ? = no CPU list.
        match = any((dll, name) in allowed or dll in whole for dll in dlls)
        status = '?' if not path else 'A' if match else 'n' if name in listed else '-'
        states[name] = ('H' if name in seen else '-') + ('L' if dlls else '-') + status
    require(states['CreateFile2'] in ('HLA', 'HL?'), 'Import/allowlist control failed')
    inputs = dict(compiler=compiler, winmd=digest(tools.winmd), missingHeaders=omitted,
                  family=digest(next(d / 'winapifamily.h' for d in tools.includes if (d / 'winapifamily.h').exists())),
                  libraries={lib.name: digest(lib) for lib in libraries},
                  otherLibraries={lib.name: digest(lib) for lib in extra},
                  otherSymbols={lib: sorted(set(names)) for lib, names in auxiliary.items()},
                  vclibs=vclibs, apiList=path.name if path else None, apiListSha256=digest(path) if path else None)
    return inputs, states, metadata(tools.winmd)


def targets(args):
    for model, sdk, cpus in (
        ('uwp', args.uwp_sdk, ('x86', 'x64', 'arm64')),
        ('uwp', args.arm_sdk, ('arm32',)),
        ('store', '8.0', ('x86', 'x64', 'arm32')),
        ('store', '8.1', ('x86', 'x64', 'arm32')),
        ('phone80', '8.0', ('x86', 'arm32')),
        ('phone81', '8.1', ('x86', 'arm32')),
    ):
        for arch in cpus:
            opts = SimpleNamespace(kits=args.kits, sdk_root=None, sdk_lib_root=None, vc_tools=None, vclibs=None)
            if model == 'uwp' and arch == 'arm32':
                opts.sdk_root = args.arm_sdk_root
                opts.sdk_lib_root = args.arm_sdk_lib_root
                opts.vc_tools = args.arm_vc
            elif model == 'store':
                opts.kits = args.store_kits
            elif model.startswith('phone'):
                opts.kits = args.phone_kits
                if model == 'phone81':
                    opts.vc_tools = args.store_kits / 'Microsoft Visual Studio 12.0/VC'
            yield WindowsTools(opts, arch, model, sdk, None)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    kits = Path(os.environ['ProgramFiles(x86)'])
    parser.add_argument('--kits', type=Path, default=kits)
    parser.add_argument('--wack', type=Path, default=kits / 'Windows Kits/10/App Certification Kit')
    parser.add_argument('--store-kits', type=Path, required=True)
    parser.add_argument('--phone-kits', type=Path, required=True)
    parser.add_argument('--clang', type=Path, required=True)
    parser.add_argument('--arm-vc', type=Path, required=True)
    parser.add_argument('--arm-sdk-root', type=Path, required=True)
    parser.add_argument('--arm-sdk-lib-root', type=Path, required=True)
    parser.add_argument('--uwp-sdk', default='10.0.26100.0')
    parser.add_argument('--arm-sdk', default='10.0.22621.0')
    parser.add_argument('--out', type=Path, required=True)
    args = parser.parse_args()
    inputs, columns, winmd = {}, {}, {}
    for tools in targets(args):
        label = f'{tools.model}/{tools.sdk}'
        key = label + '/' + tools.arch
        print(key, flush=True)
        inputs[key], columns[key], winmd[label] = inspect(tools, args)
    # Transpose into one row per API to make CPU differences visible.
    native = {name: ' '.join(column[name] for column in columns.values()) for name in SYMBOLS}
    members = {name: ' '.join('Y' if col[name] else '-' for col in winmd.values())
               for name in next(iter(winmd.values()))}
    report = dict(nativeTargets=list(columns), native=native, winmdTargets=list(winmd), winmd=members, inputs=inputs)
    args.out.write_text(json.dumps(report, indent=2) + '\n', encoding='utf8', newline='\n')


if __name__ == '__main__':
    main()
