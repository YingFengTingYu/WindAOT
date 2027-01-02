"""Exercise the Store/Phone DNS bridge on a Windows desktop. No app activation."""
from argparse import ArgumentParser
import ctypes
import os
from pathlib import Path
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
WINDOWS = ROOT / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
from windows_tools import WindowsTools, require, tool_arguments


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    tool_arguments(parser)
    args = parser.parse_args()
    require(ctypes.sizeof(ctypes.c_void_p) == 8, 'Use x64 Python and .NET')
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    with tempfile.TemporaryDirectory(prefix='wind-forward-') as temp:
        work = Path(temp)
        tools.env.update(TEMP=temp, TMP=temp)
        symbols = ['create', 'free', 'cancel', 'lookup', 'item']
        (work / 'probe.def').write_text('EXPORTS\n' + ''.join('windaot_dns_' + s + '\n' for s in symbols),
                                        encoding='ascii')
        subprocess.run([tools.tool('cl'), '/nologo', '/c', '/utf-8', '/O2', '/MD', '/EHsc', '/DNOMINMAX',
                        '/DWINAPI_FAMILY=WINAPI_FAMILY_APP', '/D_WIN32_WINNT=0x0602',
                        '/I' + str(ROOT / 'runtime/core'), WINDOWS / 'LegacyDns.cpp'],
                       cwd=work, env=tools.env, check=True)
        env = dict(tools.env, LIB=os.pathsep.join(str(lib) for lib in tools.libs if lib != tools.crt))
        subprocess.run([tools.tool('link'), '/nologo', '/dll', '/def:probe.def', 'LegacyDns.obj',
                        '/out:probe.dll', 'WindowsApp.lib'], cwd=work, env=env, check=True)
        for host in ['false', 'true']:
            print('Desktop ' + ('.NET baseline' if host == 'false' else 'WinRT bridge'), flush=True)
            subprocess.run(['dotnet', 'build', HERE, '-c', 'Release', '--artifacts-path', work / host,
                            '-p:NuGetAudit=false', '-p:HostProbe=' + host, '-o', work / 'bin'],
                           cwd=work, env=env, check=True)
            subprocess.run(['dotnet', work / 'bin/Forward.dll', work / 'probe.dll'],
                           cwd=work, env=env, check=True, timeout=35)


if __name__ == '__main__':
    main()
