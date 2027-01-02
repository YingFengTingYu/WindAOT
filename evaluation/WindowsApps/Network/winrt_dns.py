"""Compile WinRT forward lookup against one SDK. Only --host runs a desktop copy."""
import argparse
import ctypes as c
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
WINDOWS = HERE.parents[2] / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
from verify_windows import MACHINES
from windows_tools import WindowsTools, require, tool_arguments


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--model', choices=('store', 'phone80', 'phone81', 'uwp'), default='uwp')
    parser.add_argument('--sdk', required=True)
    parser.add_argument('--arch', choices=('x86', 'x64', 'arm32', 'arm64'), default='x64')
    parser.add_argument('--arm-compiler', type=Path, help='Optional v143 Hostx64/arm/cl.exe for 8.x')
    parser.add_argument('--host', action='store_true')
    tool_arguments(parser)
    args = parser.parse_args()
    require(not args.host or (args.model == 'uwp' and args.arch == 'x64' and c.sizeof(c.c_void_p) == 8),
            'The desktop run requires the x64 UWP SDK and x64 Python')
    require(args.sdk == {'phone80': '8.0', 'phone81': '8.1'}.get(args.model, args.sdk), 'Mismatched Phone SDK')
    tools = WindowsTools(args, args.arch, args.model, args.sdk, None)
    compiler, options = tools.tool('cl'), []
    if args.arm_compiler:
        require(not tools.modern and args.arch == 'arm32', 'Use --arm-compiler only with 8.x ARM32')
        compiler = args.arm_compiler.resolve()
        options += ['/DDN2CPP_LEGACY_WINDOWS', '/D_HAS_CHAR16_T_LANGUAGE_SUPPORT=1',
                    '/DWIND_CRT_VERSION=' + ('1700' if tools.sdk == '8.0' else '1800'),
                    '/FI' + str(WINDOWS / 'Legacy.h'), '/Zc:tlsGuards-', '/Zc:sizedDealloc-']
    with tempfile.TemporaryDirectory(prefix='wind-lookup-') as temp:
        tools.env.update(TEMP=temp, TMP=temp)
        subprocess.run([compiler, '/nologo', '/c', '/MD', '/O2', '/EHsc', '/DWIN32_LEAN_AND_MEAN',
                        '/DWINAPI_FAMILY=' + tools.family, *options, HERE / 'winrt_dns.cpp'],
                       cwd=temp, env=tools.env, check=True)
        obj = Path(temp, 'winrt_dns.obj').read_bytes()
        require(int.from_bytes(obj[:2], 'little') == MACHINES[args.arch], 'Wrong object architecture')
        print('PASS declarations', args.model, args.sdk, args.arch, flush=True)
        if args.host:
            env = dict(tools.env, LIB=os.pathsep.join(str(lib) for lib in tools.libs if lib != tools.crt))
            subprocess.run([tools.tool('link'), '/nologo', '/dll', '/out:lookup.dll', 'winrt_dns.obj', 'WindowsApp.lib'],
                           cwd=temp, env=env, check=True)
            subprocess.run([sys.executable, '-B', Path(__file__).resolve(), '--run'],
                           cwd=temp, env=env, check=True, timeout=12)


def run():
    lookup = c.CDLL(str(Path('lookup.dll').resolve())).lookup_local
    lookup.argtypes = [c.POINTER(c.c_uint32), c.POINTER(c.c_uint32)]
    lookup.restype = c.c_int32
    local, remote = c.c_uint32(), c.c_uint32()
    hr = lookup(c.byref(local), c.byref(remote))
    require(hr == 0 and remote.value > 0, f'WinRT lookup failed: 0x{hr & 0xffffffff:08X}')
    print('PASS WinRT GetHostNames and localhost endpoint pairs', local.value, remote.value)


if __name__ == '__main__':
    run() if sys.argv[1:] == ['--run'] else main()
