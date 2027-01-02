"""Exercise the Store and Phone 8.x StreamSocket DnHttp ABI on loopback.

py -3 -B evaluation/WindowsApps/Http/store.py
Build a desktop-CRT test DLL using the host x64 tools. This tests neither
AppContainer capabilities nor a guest OS. No certificate is installed.
"""
from argparse import ArgumentParser
from concurrent.futures import ThreadPoolExecutor
from contextlib import contextmanager
import ctypes as c
from pathlib import Path
import subprocess
import sys
import tempfile

from check import (Endpoint, Native, WINDOWS, WindowsTools, basic, build_probe,
                   cancellation, local_server, require, tool_arguments)

LARGE_CHUNK = bytes(range(256)) * 4097  # One write crossing the 1 MiB queue limit.


@contextmanager
def apartment(mode):
    winrt = c.WinDLL('combase.dll')
    winrt.RoUninitialize.restype = None
    require(winrt.RoInitialize(mode) >= 0, f'RoInitialize({mode}) failed')
    try:
        yield
    finally:
        winrt.RoUninitialize()


class StoreEndpoint(Endpoint):
    def do_GET(self):
        if self.path == '/version':
            # No Content-Length. HTTP/1.0 signals the end of the body by closing.
            self.protocol_version = self.request_version
            self.send_response(200)
            self.send_header('Connection', 'close')
            self.end_headers()
            self.wfile.write(self.request_version.encode('ascii'))
            self.close_connection = True
        elif self.path == '/bad-length':
            self.send_response(200)
            self.send_header('Content-Length', 'unknown')
            self.send_header('Connection', 'close')
            self.end_headers()
            self.close_connection = True
        elif self.path == '/empty':
            self.send_response(204)
            self.end_headers()
        else:
            super().do_GET()

    def do_POST(self):
        if self.path not in ('/incremental', '/duplex'):
            return super().do_POST()
        if self.headers.get('Transfer-Encoding', '').lower() != 'chunked' or 'Content-Length' in self.headers:
            return self.send_error(400, 'Expected a chunked upload')
        payload = bytearray()
        while True:
            line = self.rfile.readline(256)
            if not line:
                return
            size = int(line.split(b';', 1)[0], 16)
            payload.extend(self.rfile.read(size))
            if self.rfile.read(2) != b'\r\n':
                return self.send_error(400, 'Bad chunk terminator')
            if not size:
                break
            if self.path == '/duplex' and payload == b'begin':
                # The producer will not send the next chunk until it sees this
                # response. Keep the response open while receiving the rest.
                self.send_response(200)
                self.send_header('Content-Length', '10')
                self.end_headers()
                self.wfile.write(b'ready')
        if self.path == '/duplex':
            self.wfile.write(b'valid' if payload == b'begin' + LARGE_CHUNK + b'end' else b'wrong')
            return
        self.send_response(201)
        self.send_header('Content-Length', str(len(payload)))
        self.send_header('X-Received', self.headers.get('X-Probe', ''))
        self.end_headers()
        self.wfile.write(payload)


def versions(api, url):
    for version, policy, expected in [(10, 1, 10), (11, 1, 11), (20, 0, 11)]:
        with api.request(url + b'/version', version=version, policy=policy) as h:
            require(api.wait_headers(h) and api.status(h) == 200, api.error(h))
            require(api.http_version(h) == expected, f'Wrong response version for HTTP {version}')
            require(api.drain(h) == (b'HTTP/1.0' if expected == 10 else b'HTTP/1.1'), 'Request version')
    with api.request(url + b'/empty') as h:
        require(api.wait_headers(h) and api.status(h) == 204 and api.drain(h) == b'', '204 response')


def lengths(api, url):
    with api.request(url + b'/bad-length') as h:
        require(not api.wait_headers(h) and api.error(h), 'Invalid response Content-Length accepted')
    with api.request(url + b'/truncated') as h:
        require(api.wait_headers(h) and api.status(h) == 200, api.error(h))
        buf = c.create_string_buffer(2)
        received = bytearray()
        while (count := api.read(h, buf, len(buf))) > 0:
            received.extend(buf[:count])
            require(len(received) <= 4, 'Unexpected data after partial body')
        require(received == b'part', 'Missing partial body')
        require(count == -1 and api.error(h), 'Premature EOF treated as success')


def trailers(api, url):
    with api.request(url + b'/trailers') as h:
        require(api.wait_headers(h) and api.status(h) == 200, api.error(h))
        require((b'x-check', b'end') not in api.fields(h), 'Trailer promoted to header')
        require(api.drain(h) == b'abc', 'Unexpected chunked content')
        require(api.trailer_count(h) == 1 and api.trailer_name(h, 0).lower() == b'x-check'
                and api.trailer_value(h, 0) == b'end', 'Missing response trailer')
        require(api.trailer_name(h, -1) is None and api.trailer_value(h, 1) is None, 'Trailer bounds')
        require(api.drain(h) == b'' and api.trailer_value(h, 0) == b'end', 'Unstable EOF or trailer')


def incremental(api, url):
    chunks = [b'first', bytes(range(256)) * 257, b'last']
    with api.request(url + b'/incremental', b'POST', [b'X-Probe: uploaded'], mode=2) as h:
        for chunk in chunks:
            buf = c.create_string_buffer(chunk, len(chunk))
            result = api.write(h, buf, len(buf))
            require(result in (1, 2), api.error(h) or 'Chunk refused')
            c.memset(buf, 0, len(buf))
            if result == 2:
                require(api.await_send_drain(h), api.error(h) or 'Upload stopped')
        api.finish_send(h)
        require(api.wait_headers(h) and api.status(h) == 201, api.error(h) or api.reason(h))
        require((b'x-received', b'uploaded') in api.fields(h), 'Missing upload header')
        require(api.drain(h) == b''.join(chunks), 'Incremental upload changed bytes')


def duplex(api, url):
    with api.request(url + b'/duplex', b'POST', mode=2) as h, ThreadPoolExecutor(2) as pool:
        try:
            require(api.write(h, b'begin', 5) == 1, 'Initial duplex upload')
            require(pool.submit(api.wait_headers, h).result(5) and api.status(h) == 200, api.error(h))
            ack = c.create_string_buffer(5)
            received = 0
            while received < len(ack):
                n = pool.submit(api.read, h, c.byref(ack, received), len(ack) - received).result(5)
                require(n > 0, api.error(h) or 'Missing early response')
                received += n
            require(ack.raw == b'ready', 'Unexpected early response')
            receiving = pool.submit(api.drain, h)
            buf = c.create_string_buffer(LARGE_CHUNK, len(LARGE_CHUNK))
            require(api.write(h, buf, len(buf)) == 2, 'Expected send backpressure beyond 1 MiB')
            c.memset(buf, 0, len(buf))
            require(pool.submit(api.await_send_drain, h).result(5) == 1, api.error(h) or 'Send queue stalled')
            require(api.write(h, b'end', 3) == 1, 'Final duplex upload')
            api.finish_send(h)
            require(receiving.result(5) == b'valid', 'Duplex upload changed bytes')
        except BaseException:
            api.abort(h)
            raise


def policy(api, url):
    for options in [dict(version=30), dict(version=20, policy=1), dict(version=20, policy=2),
                    dict(limit=1), dict(multiple=1), dict(multiple=1, use_proxy=False),
                    dict(idle=10), dict(lifetime=30),
                    dict(mode=2, version=10, policy=1), dict(headers=[b'Content-Length: 2'])]:
        with api.request(url + b'/unexpected', **options) as h:
            require(not api.wait_headers(h) and api.error(h), f'Unexpectedly accepted {options}')
            require(not api.status(h) and not api.http_version(h) and not api.header_count(h), 'Partial response')
            require(not api.write(h, b'x', 1) and not api.await_send_drain(h), 'Upload for failed request')
            api.finish_send(h)


def untrusted_tls(api):
    with local_server(tls=True) as (server, url):
        with api.request(url + b'/unexpected') as h:
            require(not api.wait_headers(h) and api.error(h) and not api.status(h), 'Accepted untrusted TLS')
            require(server.handshake.wait(2), f'Failed before TLS handshake: {api.error(h)}')
            require(b'0x800B0109' in api.error(h), f'Expected an untrusted root: {api.error(h)}')
            print('Untrusted loopback certificate rejected:', api.error(h), flush=True)


def test():
    api = Native()
    with local_server(handler=StoreEndpoint) as (server, url):
        def ui_thread():
            with apartment(0):  # RO_INIT_SINGLETHREADED, like CoreWindow.
                basic(api, url)
                incremental(api, url)

        with ThreadPoolExecutor(1) as pool:
            pool.submit(ui_thread).result(10)
            print('PASS STA', flush=True)
        for case in (basic, versions, lengths, trailers, incremental, duplex, policy):
            case(api, url)
            print('PASS', case.__name__, flush=True)
        cancellation(api, server, url)
        print('PASS cancellation', flush=True)
    untrusted_tls(api)
    print('PASS Store and Phone 8.x StreamSocket HTTP local ABI')


def main():
    parser = ArgumentParser(description=__doc__)
    parser.add_argument('--sdk', default='10.0.26100.0', help='Desktop build SDK')
    tool_arguments(parser)
    args = parser.parse_args()
    require(c.sizeof(c.c_void_p) == 8, 'Use x64 Python')
    tools = WindowsTools(args, 'x64', 'uwp', args.sdk, None)
    with tempfile.TemporaryDirectory(prefix='wind-store-http-') as work:
        tools.env['TEMP'] = tools.env['TMP'] = work
        desktop = build_probe(tools, work, WINDOWS / 'StoreHttp.cpp', store=True)
        subprocess.run([sys.executable, '-B', Path(__file__).resolve(), '--probe'],
                       cwd=work, env=desktop, check=True, timeout=45)


if __name__ == '__main__':
    if sys.argv[1:] == ['--probe']:
        # Like WindowsHost, keep the process MTA alive while WinRT objects
        # survive between calls into the native transport on different threads.
        with apartment(1):  # RO_INIT_MULTITHREADED
            test()
    else:
        main()
