"""Check the portable HTTP path against a local server with TLS explicitly disabled."""
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
import os
import subprocess
import sys
import threading


class Server(HTTPServer):
    def get_request(self):
        sock, addr = super().get_request()
        self.connections += 1
        sock.settimeout(3)
        return sock, addr


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        self.server.paths.append(self.path)
        if self.path == "/plain":
            self.send_response(200)
            self.send_header("Content-Length", "5")
            self.end_headers()
            self.wfile.write(b"ready")
        elif self.path == "/redirect":
            self.send_response(302)
            self.send_header("Location", f"https://127.0.0.1:{self.server.server_port}/secure")
            self.send_header("Content-Length", "0")
            self.end_headers()
        else:
            self.send_error(400)


with Server(("127.0.0.1", 0), Handler) as server:
    server.connections = 0
    server.paths = []
    thread = threading.Thread(target=server.serve_forever, daemon=True)
    thread.start()
    try:
        proc = subprocess.run([Path(sys.argv[1]).resolve(strict=True), str(server.server_port)], timeout=25,
                              env=dict(os.environ, NO_PROXY="127.0.0.1", no_proxy="127.0.0.1"))
    finally:
        server.shutdown()
        thread.join()
    if proc.returncode or server.connections != 2 or server.paths != ["/plain", "/redirect"]:
        raise SystemExit(f"native={proc.returncode} connections={server.connections} requests={server.paths}")
    print("PASS two plain requests only, no TLS connection, policy or redirect fallback")
