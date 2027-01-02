"""Check the managed probe against an ephemeral local endpoint, outside AppContainer."""
import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import subprocess
from threading import Event, Thread


class Endpoint(BaseHTTPRequestHandler):
    def log_message(self, *args):
        pass

    def reply(self, status, data):
        self.server.requests.append((self.command, self.path))
        self.send_response(status)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('Content-Type', 'application/octet-stream')
        if self.command == 'POST':
            self.send_header('X-Received', self.headers.get('X-Probe', ''))
        self.end_headers()
        if self.command != 'HEAD':
            self.wfile.write(data)

    def do_GET(self):
        if self.path == '/headers':
            self.server.requests.append((self.command, self.path))
            self.server.release.wait(6)
        else:
            self.reply(200, b'probe')

    def do_HEAD(self):
        self.reply(200, b'probe')

    def do_POST(self):
        self.reply(201, self.rfile.read(int(self.headers['Content-Length'])))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('probe', type=Path, help='HttpProbe.dll or the AOT executable with --native')
    parser.add_argument('--native', action='store_true')
    parser.add_argument('--versions', action='store_true', help='Also check explicit HTTP/1.1 policies')
    args = parser.parse_args()
    command = ([] if args.native else ['dotnet']) + [str(args.probe.resolve(strict=True))]
    if args.versions:
        Endpoint.protocol_version = 'HTTP/1.1'
    with ThreadingHTTPServer(('127.0.0.1', 0), Endpoint) as server:
        server.requests = []
        server.release = Event()
        Thread(target=server.serve_forever, daemon=True).start()
        try:
            for mode in (['extended', 'higher', 'echo'] if args.versions else ['echo']):
                server.requests.clear()
                argument = f'{mode} http://127.0.0.1:{server.server_port}/'
                subprocess.run([*command, argument], timeout=25, check=True)
                expected = [('GET', '/'), ('HEAD', '/')]
                if mode == 'echo':
                    expected += [('POST', '/'), ('GET', '/headers')]
                if server.requests != expected:
                    raise RuntimeError(f'Unexpected request sequence: {server.requests}')
        finally:
            server.release.set()
            server.shutdown()


if __name__ == '__main__':
    main()
