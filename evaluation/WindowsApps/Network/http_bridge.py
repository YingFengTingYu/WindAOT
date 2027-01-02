"""Call the managed DnHttp transport against each native Windows DLL on loopback."""
from argparse import ArgumentParser
from pathlib import Path
import ctypes
import subprocess
import sys
import tempfile

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parent / 'Http'))
from check import WINDOWS, WindowsTools, build_probe, local_server, require, tool_arguments


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    tool_arguments(parser)
    args = parser.parse_args()
    require(ctypes.sizeof(ctypes.c_void_p) == 8, 'Use x64 Python and .NET')
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    with tempfile.TemporaryDirectory(prefix='wind-http-bridge-') as temp:
        work = Path(temp)
        tools.env.update(TEMP=temp, TMP=temp)
        subprocess.run(['dotnet', 'build', HERE / 'HttpBridge', '-c', 'Release', '--artifacts-path', work / 'obj',
                        '-p:NuGetAudit=false', '-o', work / 'bin'], check=True, env=tools.env)
        for name, code in [('StoreHttp', '0x800B0109'), ('WindowsWebHttp', '0x80072F0D'), ('WindowsHttp', '12175')]:
            desktop = build_probe(tools, temp, WINDOWS / (name + '.cpp'), store=name == 'StoreHttp')
            with local_server() as (plain, _), local_server(tls=True) as (tls, _):
                subprocess.run(['dotnet', work / 'bin/HttpBridge.dll', work / 'probe.dll',
                                str(plain.server_port), str(tls.server_port), code],
                               cwd=work, env=desktop, check=True, timeout=35)
                require(tls.handshake.is_set(), 'Failed before reaching the local TLS server')


if __name__ == '__main__':
    main()
