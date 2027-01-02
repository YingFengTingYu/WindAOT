"""Run a local TLS peer for a managed .NET or verified Store/UWP desktop control."""
from argparse import ArgumentParser
import base64
import json
from pathlib import Path
import socketserver
import ssl
import subprocess
import sys
import tempfile
import threading

HERE = Path(__file__).resolve().parent
sys.path.insert(0, str(HERE.parents[1]))
import console_host
from evidence import image_record, load
from windows_tools import require, tool_arguments


class Peer(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.settimeout(30)
        with self.server.context.wrap_socket(self.request, server_side=True) as channel:
            require(channel.selected_alpn_protocol() == 'wind-echo/1', 'Missing echo ALPN')
            data = bytearray()
            while len(data) < 33001:
                block = channel.recv(8192)
                if not block:
                    raise RuntimeError('Incomplete TLS request')
                data.extend(block)
            require(data == bytes((i * 53 + 31) & 255 for i in range(33001)), 'Unexpected TLS request')
            channel.sendall(data)
            version = channel.version()
            channel.unwrap().close()
            self.server.versions.append(version)


def build(project, work):
    subprocess.run(['dotnet', 'build', project, '-c', 'Release', '--artifacts-path', work / 'obj',
                    '-p:NuGetAudit=false', '-o', work / 'bin'], check=True)


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--export', type=Path, help='Run a desktop control of this audited app export')
    parser.add_argument('--out', type=Path, help='Save the verified exported package and control results')
    parser.add_argument('--api-list', type=Path)
    parser.add_argument('--timeout', type=int, default=55)
    tool_arguments(parser)
    args = parser.parse_args()
    if args.out and not args.export:
        parser.error('--out requires --export')
    if args.export:
        project = load(args.export / 'windaot.json')
        require(project['app'] == 'TlsTcp', 'Expected the TlsTcp probe')
        row = image_record(args.export, False)
    with tempfile.TemporaryDirectory(prefix='wind-tls-tcp-') as temp:
        work = Path(temp)
        fixtures = work / 'identities'
        build(HERE.parents[2] / 'PortableTLS/Managed/Fixtures', work)
        subprocess.run(['dotnet', work / 'bin/Fixtures.dll', fixtures], check=True)
        root = base64.b64encode((fixtures / 'root.der').read_bytes()).decode('ascii')
        pem = ssl.DER_cert_to_PEM_cert((fixtures / 'rsa-direct.der').read_bytes())
        key = base64.encodebytes((fixtures / 'rsa.pk8').read_bytes()).decode('ascii')
        identity = work / 'peer.pem'
        identity.write_text(pem + '-----BEGIN PRIVATE KEY-----\n' + key + '-----END PRIVATE KEY-----\n', encoding='ascii')
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.set_alpn_protocols(['wind-echo/1'])
        context.load_cert_chain(identity)
        names = []
        context.set_servername_callback(lambda sock, name, ctx: names.append(name))
        if not args.export:
            build(HERE, work)
        with socketserver.TCPServer(('127.0.0.1', 0), Peer) as server:
            server.versions = []
            server.context = context
            worker = threading.Thread(target=server.serve_forever, daemon=True)
            worker.start()
            args.argument = [str(server.server_address[1]), root]
            try:
                if args.export:
                    args.argument.append('--verify-exit')
                    args.expected_exit_code = 73
                    console_host.run(args)
                else:
                    subprocess.run(['dotnet', work / 'bin/TlsTcp.dll', *args.argument],
                                   cwd=work, check=True, timeout=args.timeout)
            finally:
                server.shutdown()
                worker.join()
            require(server.versions == ['TLSv1.2', 'TLSv1.3'], 'Missing TLS sessions')
            require(names == ['server.example.test'] * 2, 'Missing SNI')
            if args.out:
                row['unpackagedControl'] = dict(versions=server.versions, sni=names[0], alpn='wind-echo/1',
                                                bytesPerDirection=33001, closeNotify=True, exitCode=73)
                args.out.write_text(json.dumps(row, indent=2) + '\n', encoding='utf-8', newline='\n')
            print('PASS TLS peer, SNI, wind-echo/1 ALPN and 33001-byte round trips')


if __name__ == '__main__':
    main()
