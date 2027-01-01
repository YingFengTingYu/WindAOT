"""Check the managed probe against an ephemeral local endpoint, outside AppContainer."""
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import subprocess
import sys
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


def main(dll):
    with ThreadingHTTPServer(('127.0.0.1', 0), Endpoint) as server:
        server.requests = []
        server.release = Event()
        Thread(target=server.serve_forever, daemon=True).start()
        try:
            argument = f'echo http://127.0.0.1:{server.server_port}/'
            subprocess.run(['dotnet', dll, argument], timeout=25, check=True)
            expected = [('GET', '/'), ('HEAD', '/'), ('POST', '/'), ('GET', '/headers')]
            if server.requests != expected:
                raise RuntimeError(f'Unexpected request sequence: {server.requests}')
        finally:
            server.release.set()
            server.shutdown()


if __name__ == '__main__':
    main(Path(sys.argv[1]))
