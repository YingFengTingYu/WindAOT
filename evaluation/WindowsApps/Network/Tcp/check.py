"""Use loopback to test desktop .NET, the Store TCP adapter, or a verified Store desktop control."""
from argparse import ArgumentParser
from contextlib import contextmanager
import os
from pathlib import Path
import socket
import socketserver
import subprocess
import sys
import tempfile
import threading

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[3]
WINDOWS = ROOT / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
sys.path.insert(0, str(HERE.parents[1]))
from windows_tools import WindowsTools, require, tool_arguments
import console_host


class Echo(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.settimeout(15)
        count = 0
        while count < 49153:
            try:
                data = self.request.recv(4096)
            except ConnectionResetError:
                # The last two clients interrupt a pending read. A reset
                # before sending any data is an expected peer close.
                if count:
                    raise
                return
            if not data:
                return
            count += len(data)
            self.request.sendall(data)
        self.request.shutdown(socket.SHUT_WR)
        with self.server.lock:
            self.server.transfers.append(count)


@contextmanager
def listening():
    with socketserver.ThreadingTCPServer(('127.0.0.1', 0), Echo) as server, socket.socket() as refused:
        refused.bind(('127.0.0.1', 0))  # reserved here but never listening
        server.lock = threading.Lock()
        server.transfers = []
        worker = threading.Thread(target=server.serve_forever, daemon=True)
        worker.start()
        try:
            yield [str(server.server_address[1]), str(refused.getsockname()[1])]
        finally:
            server.shutdown()
            worker.join()
    require(server.transfers == [49153, 49153], 'Incomplete loopback transfers')


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--export', type=Path, help='Run only the desktop control of this Store export')
    parser.add_argument('--sdk', default='10.0.26100.0')
    parser.add_argument('--api-list', type=Path)
    parser.add_argument('--timeout', type=int, default=45)
    tool_arguments(parser)
    args = parser.parse_args()
    if args.export:
        for marker in (False, True):
            with listening() as ports:
                args.argument = ports + (['--verify-exit'] if marker else [])
                args.expected_exit_code = 73 if marker else 0
                console_host.run(args)
        print('PASS verified Store desktop control including managed exit marker')
        return
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    with tempfile.TemporaryDirectory(prefix='wind-tcp-') as temp:
        work = Path(temp)
        tools.env.update(TEMP=temp, TMP=temp)
        symbols = ['create', 'free', 'close', 'begin', 'end', 'cancel', 'connect', 'read', 'write']
        (work / 'probe.def').write_text('EXPORTS\n' + ''.join('windaot_tcp_' + s + '\n' for s in symbols),
                                        encoding='ascii')
        subprocess.run([tools.tool('cl'), '/nologo', '/c', '/utf-8', '/O2', '/MD', '/EHsc', '/DNOMINMAX',
                        '/DWINAPI_FAMILY=WINAPI_FAMILY_APP', '/D_WIN32_WINNT=0x0602',
                        '/I' + str(ROOT / 'runtime/core'), WINDOWS / 'StoreTcp.cpp'],
                       cwd=work, env=tools.env, check=True)
        env = dict(tools.env, LIB=os.pathsep.join(str(lib) for lib in tools.libs if lib != tools.crt))
        subprocess.run([tools.tool('link'), '/nologo', '/dll', '/def:probe.def', 'StoreTcp.obj',
                        '/out:probe.dll', 'WindowsApp.lib'], cwd=work, env=env, check=True)
        for host in ['false', 'true']:
            print('Desktop ' + ('.NET baseline' if host == 'false' else 'WinRT bridge'), flush=True)
            subprocess.run(['dotnet', 'build', HERE, '-c', 'Release', '--artifacts-path', work / host,
                            '-p:NuGetAudit=false', '-p:HostProbe=' + host, '-o', work / 'bin'],
                           cwd=work, env=env, check=True)
            with listening() as ports:
                subprocess.run(['dotnet', work / 'bin/Tcp.dll', *ports, work / 'probe.dll'],
                               cwd=work, env=env, check=True, timeout=args.timeout)


if __name__ == '__main__':
    main()
