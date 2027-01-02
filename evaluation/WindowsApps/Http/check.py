"""Run the UWP HTTP call ABI against loopback only, outside AppContainer.

python -B evaluation/WindowsApps/Http/check.py --sdk 10.0.26100.0
The DLL uses the desktop CRT so Python can load it without a package, a
certificate installation or a loopback exemption. Also link the same object
with the Store CRT. This does not test the package's network capabilities.
"""
from argparse import ArgumentParser
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import ctypes as c
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import os
from pathlib import Path
import re
import ssl
import subprocess
import sys
import tempfile
from threading import Event, Thread

ROOT = Path(__file__).resolve().parents[3]
WINDOWS = ROOT / 'src/WindAOT/templates/windows'
sys.path.insert(0, str(WINDOWS))
from windows_tools import WindowsTools, tool_arguments, require


class Endpoint(BaseHTTPRequestHandler):
    protocol_version = 'HTTP/1.1'

    def log_message(self, *args):
        pass

    def handle(self):
        try:
            super().handle()
        except ConnectionResetError:
            # The client deliberately aborts pending reads and the TLS handshake.
            pass

    def do_POST(self):
        data = self.rfile.read(int(self.headers['Content-Length']))
        self.send_response(201)
        self.send_header('Content-Length', str(len(data)))
        self.send_header('X-Received', self.headers['X-Probe'])
        self.end_headers()
        self.wfile.write(data)

    def do_HEAD(self):
        self.send_response(200)
        self.send_header('Content-Length', '42')
        self.end_headers()

    def do_GET(self):
        if self.path == '/headers':
            self.server.entered.set()
            self.server.release.wait(6)
            return
        if self.path == '/body':
            self.send_response(200)
            self.send_header('Content-Length', '8')
            self.end_headers()
            self.wfile.write(b'part')
            self.server.entered.set()
            self.server.release.wait(6)
            return
        if self.path == '/redirect':
            self.send_response(302)
            self.send_header('Location', '/unexpected')
            self.send_header('Content-Length', '0')
            self.end_headers()
            return
        if self.path == '/missing?q=test%20value':
            self.send_response(404, 'Not Here')
            self.send_header('Set-Cookie', 'a=1; Expires=Wed, 01 Jan 2042 00:00:00 GMT')
            self.send_header('Set-Cookie', 'b=2')
            self.send_header('Transfer-Encoding', 'chunked')
            self.end_headers()
            self.wfile.write(b'3\r\nabc\r\n3\r\ndef\r\n0\r\n\r\n')
            return
        if self.path == '/truncated':
            self.send_response(200)
            self.send_header('Content-Length', '40')
            self.send_header('Connection', 'close')
            self.end_headers()
            self.wfile.write(b'part')
            self.close_connection = True
            return
        if self.path == '/trailers':
            self.send_response(200)
            self.send_header('Trailer', 'X-Check')
            self.send_header('Transfer-Encoding', 'chunked')
            self.end_headers()
            self.wfile.write(b'3\r\nabc\r\n0\r\nX-Check: end\r\n\r\n')
            return
        self.server.unexpected.append(self.path)
        self.send_error(400)


@contextmanager
def local_server(tls=False, handler=Endpoint):
    with ThreadingHTTPServer(('127.0.0.1', 0), handler) as server, tempfile.TemporaryDirectory() as keys:
        server.entered, server.release, server.unexpected = Event(), Event(), []
        if tls:
            # Ephemeral untrusted leaf, no store changes.
            subprocess.run(['pwsh', '-NoProfile', '-Command', '''
                $ErrorActionPreference = "Stop"
                $rsa = [System.Security.Cryptography.RSA]::Create(2048)
                $req = [System.Security.Cryptography.X509Certificates.CertificateRequest]::new(
                    "CN=127.0.0.1", $rsa, "SHA256", [System.Security.Cryptography.RSASignaturePadding]::Pkcs1)
                $names = [System.Security.Cryptography.X509Certificates.SubjectAlternativeNameBuilder]::new()
                $names.AddIpAddress([Net.IPAddress]::Loopback)
                $req.CertificateExtensions.Add($names.Build())
                $now = [DateTimeOffset]::UtcNow
                $cert = $req.CreateSelfSigned($now.AddMinutes(-5), $now.AddHours(1))
                $cert.ExportCertificatePem() | Set-Content -Encoding ascii leaf.crt
                $rsa.ExportPkcs8PrivateKeyPem() | Set-Content -Encoding ascii leaf.key
            '''], check=True, cwd=keys)
            ctx = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
            ctx.load_cert_chain(Path(keys, 'leaf.crt'), Path(keys, 'leaf.key'))
            server.handshake = Event()
            ctx.set_servername_callback(lambda *_: server.handshake.set())
            server.socket = ctx.wrap_socket(server.socket, server_side=True)
        thread = Thread(target=server.serve_forever, args=(0.02,), daemon=True)
        thread.start()
        try:
            scheme = 'https' if tls else 'http'
            yield server, f'{scheme}://127.0.0.1:{server.server_port}'.encode()
        finally:
            server.release.set()
            server.shutdown()
            thread.join()
        require(not server.unexpected, f'Unexpected request: {server.unexpected}')


class Native:
    def __init__(self):
        lib = c.CDLL(str(Path('probe.dll').resolve()))
        p, i, s = c.c_void_p, c.c_int32, c.c_char_p

        def bind(name, result, *args):
            fn = getattr(lib, 'dn2cpp_http2_call_' + name)
            fn.argtypes, fn.restype = args, result
            setattr(self, name, fn)

        bind('open', p, s, s, c.POINTER(s), i, i, p, i, i, i, i, i, i, i)
        for name in ('abort', 'free', 'finish_send'):
            bind(name, None, p)
        for name in ('wait_headers', 'status', 'http_version', 'header_count', 'trailer_count', 'await_send_drain'):
            bind(name, i, p)
        for name in ('reason', 'error'):
            bind(name, s, p)
        for name in ('header_name', 'header_value', 'trailer_name', 'trailer_value'):
            bind(name, s, p, i)
        for name in ('read', 'write'):
            bind(name, i, p, p, i)

    @contextmanager
    def request(self, url, method=b'GET', headers=(), body=None, mode=0, version=11, policy=0,
                idle=60, lifetime=0, limit=0, multiple=0, use_proxy=True):
        lines = (c.c_char_p * len(headers))(*headers)
        options = (1 if multiple else 0) | (0 if use_proxy else 2)
        h = self.open(method, url, lines, len(headers), mode, body, len(body) if body else 0,
                      version, policy, idle, lifetime, limit, options)
        require(h, 'Null call handle')
        try:
            yield h
        finally:
            self.free(h)

    def fields(self, h):
        return [(self.header_name(h, j).lower(), self.header_value(h, j)) for j in range(self.header_count(h))]

    def drain(self, h):
        body = bytearray()
        data = c.create_string_buffer(273)
        while True:
            n = self.read(h, data, len(data))
            if n <= 0:
                require(n == 0 and not self.error(h), self.error(h))
                return bytes(body)
            body.extend(data[:n])


def basic(api, url):
    with api.request(url + b'/missing?q=test%20value#ignored') as h:
        require(api.wait_headers(h) and api.status(h) == 404, api.error(h))
        require(api.http_version(h) == 11 and api.reason(h) == b'Not Here', 'Response status line')
        require([v for k, v in api.fields(h) if k == b'set-cookie'] ==
                [b'a=1; Expires=Wed, 01 Jan 2042 00:00:00 GMT', b'b=2'], api.fields(h))
        require(api.header_name(h, -1) is None and api.header_value(h, api.header_count(h)) is None, 'Index bounds')
        require(api.read(h, None, 0) == 0 and api.drain(h) == b'abcdef', 'Nonconsuming probe or chunked body')
        require(api.read(h, None, 0) == 0 and not api.trailer_count(h), 'Stable EOF')
    with api.request(url + b'/redirect') as h:
        require(api.wait_headers(h) and api.status(h) == 302 and api.drain(h) == b'', 'Followed redirect')
    with api.request(url + b'/head', b'HEAD', use_proxy=False) as h:
        require(api.wait_headers(h) and api.status(h) == 200 and api.drain(h) == b'', 'HEAD body length')
    original = bytes(range(256)) * 180
    buf = c.create_string_buffer(original, len(original))
    with api.request(url + b'/echo', b'POST', [b'X-Probe: echoed', b'Content-Length: 46080'], buf, 1) as h:
        c.memset(buf, 0, len(buf))
        require(api.wait_headers(h) and api.status(h) == 201, api.error(h))
        require((b'x-received', b'echoed') in api.fields(h) and api.drain(h) == original, 'Body ownership')


def cancellation(api, server, url):
    for path in (b'/headers', b'/body'):
        server.entered.clear()
        server.release = Event()
        with api.request(url + path) as h, ThreadPoolExecutor(1) as pool:
            if path == b'/headers':
                blocked = pool.submit(api.wait_headers, h)
            else:
                require(api.wait_headers(h), api.error(h))
                data = c.create_string_buffer(8)
                first = pool.submit(api.read, h, data, 8)
                require(first.result(2) == 4 and data[:4] == b'part', 'Streaming read')
                blocked = pool.submit(api.read, h, data, 8)
            require(server.entered.wait(3) and not blocked.done(), 'Did not reach pending I/O')
            api.abort(h)
            api.abort(h)
            require(blocked.result(2) == (0 if path == b'/headers' else -1) and api.error(h), 'Abort')
            server.release.set()


def test(web):
    api = Native()
    with local_server() as (server, url):
        basic(api, url)
        for path in (b'/truncated', b'/trailers'):
            with api.request(url + path) as h:
                if web and path == b'/trailers':
                    require(not api.wait_headers(h) and api.error(h), 'Ignored unsupported trailers')
                    continue
                require(api.wait_headers(h), api.error(h))
                data = c.create_string_buffer(10)
                require(api.read(h, data, len(data)) > 0, 'Missing partial body')
                require(api.read(h, data, len(data)) == -1 and api.error(h), 'Missing stream failure')
        for options in [dict(mode=2), dict(version=30), dict(version=20, policy=1),
                        dict(limit=1), dict(multiple=1), dict(multiple=1, use_proxy=False),
                        dict(idle=10), dict(lifetime=30),
                        dict(headers=[b'Host: example.invalid']), dict(headers=[b'Content-Length: 2']),
                        dict(headers=[b'X-Probe: unsafe\r\nOther: 2'])]:
            with api.request(url + b'/unexpected', **options) as h:
                require(not api.wait_headers(h) and api.error(h), f'Silent fallback: {options}')
                require(not api.status(h) and not api.http_version(h) and not api.header_count(h), 'Partial headers')
                require(not api.write(h, b'x', 1) and not api.await_send_drain(h), 'Accepted refused upload')
                api.finish_send(h)
        cancellation(api, server, url)
    with local_server(tls=True) as (server, url):
        with api.request(url + b'/unexpected') as h:
            # Windows.Web.Http surfaces HRESULT_FROM_WIN32(ERROR_INTERNET_INVALID_CA);
            # WinHTTP reports ERROR_WINHTTP_SECURE_FAILURE.
            expected = b'0x80072F0D' if web else b'12175'
            require(not api.wait_headers(h) and expected in (api.error(h) or b''), f'TLS error: {api.error(h)}')
    print('PASS', 'Windows.Web.Http' if web else 'WinHTTP', 'local ABI, streaming, abort, redirect, policy and untrusted TLS')


def build_probe(tools, work, src, *, store=False, defines=()):
    minimum = '0x0602' if store else '0x0A00'
    header = (ROOT / 'runtime/core/dn2cpp_core.h').read_text(encoding='utf8')
    symbols = re.findall(r'^(?:Dn2CppHttp2Call\*|int32_t|void|const char\*)\s+(dn2cpp_http2_call_\w+)\(', header, re.M)
    require(len(symbols) == 18, 'Unexpected DnHttp ABI')
    Path(work, 'probe.def').write_text('EXPORTS\n' + '\n'.join(symbols) + '\n', encoding='ascii')
    subprocess.run([tools.tool('cl'), '/nologo', '/c', '/utf-8', '/O2', '/MD', '/EHsc',
                    '/DWINAPI_FAMILY=WINAPI_FAMILY_APP', f'/D_WIN32_WINNT={minimum}', '/DNOMINMAX',
                    '/DDN2CPP_WINDOWS_APP', *('/D' + d for d in defines), '/I' + str(ROOT / 'runtime/core'), src],
                   cwd=work, env=tools.env, check=True)
    cmd = [tools.tool('link'), '/nologo', '/dll', '/def:probe.def', src.stem + '.obj', 'WindowsApp.lib']
    if not store:
        subprocess.run([*cmd, '/APPCONTAINER', '/out:store.dll'], cwd=work, env=tools.env, check=True)
    desktop = dict(tools.env, LIB=os.pathsep.join(str(lib) for lib in tools.libs if lib != tools.crt))
    subprocess.run([*cmd, '/out:probe.dll'], cwd=work, env=desktop, check=True)
    return desktop


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0')
    parser.add_argument('--web', action='store_true', help='Exercise the Windows.Web.Http implementation')
    tool_arguments(parser)
    args = parser.parse_args()
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    require(c.sizeof(c.c_void_p) == 8, 'Use x64 Python')
    with tempfile.TemporaryDirectory(prefix='wind-http-') as work:
        src = WINDOWS / ('WindowsWebHttp.cpp' if args.web else 'WindowsHttp.cpp')
        desktop = build_probe(tools, work, src)
        subprocess.run([sys.executable, '-B', Path(__file__).resolve(), '--probe', 'web' if args.web else 'winhttp'],
                       cwd=work, env=desktop, check=True, timeout=45)


if __name__ == '__main__':
    test(sys.argv[2] == 'web') if sys.argv[1:2] == ['--probe'] else main()
