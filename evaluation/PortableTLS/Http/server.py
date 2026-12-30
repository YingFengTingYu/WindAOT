import http.server, ssl, threading, pathlib
root=pathlib.Path(__file__).resolve().parent
class Handler(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path=="/redirect":
            self.send_response(302); self.send_header('Location',f'https://localhost:{tls.server_port}/'); self.end_headers(); return
        response=b'portable-tls-ok'; self.send_response(200); self.send_header('Content-Length',str(len(response))); self.end_headers(); self.wfile.write(response)
plain=http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler)
tls=http.server.ThreadingHTTPServer(('127.0.0.1',0),Handler)
ctx=ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER); ctx.load_cert_chain(root/'server.crt',root/'server.key'); tls.socket=ctx.wrap_socket(tls.socket,server_side=True)
(root/'ports.tmp').write_text(f'{plain.server_port} {tls.server_port}\n')
(root/'ports.tmp').replace(root/'ports')
threading.Thread(target=plain.serve_forever,daemon=True).start(); tls.serve_forever()
