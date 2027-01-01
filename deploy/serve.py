"""Read-only, single-origin static server for the private Android preview."""

from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import os
from pathlib import Path
import re
import shutil
import socket
import ssl
import sys
from urllib.parse import unquote


TYPES = {
    ".html": "text/html; charset=utf-8", ".css": "text/css; charset=utf-8",
    ".js": "text/javascript; charset=utf-8", ".mjs": "text/javascript; charset=utf-8",
    ".json": "application/json", ".webmanifest": "application/manifest+json",
    ".wasm": "application/wasm", ".dat": "application/octet-stream",
    ".png": "image/png", ".svg": "image/svg+xml", ".ico": "image/x-icon",
    ".woff2": "font/woff2", ".woff": "font/woff", ".ttf": "font/ttf",
    ".wav": "audio/wav", ".mp3": "audio/mpeg",
}
PATH = re.compile(r"(?:[a-zA-Z0-9_-][a-zA-Z0-9_.-]*/)*[a-zA-Z0-9_-][a-zA-Z0-9_.-]*")
CSP = ("default-src 'self'; base-uri 'self'; object-src 'none'; frame-ancestors 'none'; "
       "script-src 'self' 'wasm-unsafe-eval'; style-src 'self' 'unsafe-inline'; "
       "img-src 'self' data:; media-src 'self' blob:; worker-src 'self' blob:")


def representation(path, header):
    qualities = {}
    for item in header.lower().split(","):
        name, _, params = item.strip().partition(";")
        try:
            qualities[name.strip()] = float(params.strip().removeprefix("q=")) if params else 1
        except ValueError:
            continue
    choices = {"br": ".br", "gzip": ".gz", "identity": ""}
    for name in sorted(choices, key=lambda n: qualities.get(n, 1 if n == "identity" else 0), reverse=True):
        candidate = Path(str(path) + choices[name])
        if qualities.get(name, 1 if name == "identity" else 0) > 0 and candidate.is_file():
            return candidate, name
    raise FileNotFoundError


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, *args):
        pass  # No URL, rehearsal, or client-address logging.

    def do_GET(self):
        name = unquote(self.path.partition("?")[0][1:] or "index.html")
        content_type = TYPES.get(Path(name).suffix)
        if not content_type or not PATH.fullmatch(name):
            self.send_error(404)
            return
        try:
            # Resolve the current pointer once per request, including the encoding choice.
            release = self.server.current.resolve(strict=True)
            root = release / "wwwroot"
            if release.parent != self.server.releases or root.is_symlink():
                raise FileNotFoundError
            file, encoding = representation(root / name, self.headers.get("Accept-Encoding", ""))
            if not file.resolve(strict=True).is_relative_to(root):
                raise FileNotFoundError
            source = file.open("rb")
        except (OSError, RuntimeError):
            self.send_error(404)
            return
        with source:
            self.send_response(200)
            self.send_header("Content-Type", content_type)
            self.send_header("Content-Length", str(os.fstat(source.fileno()).st_size))
            self.send_header("Vary", "Accept-Encoding")
            if encoding != "identity":
                self.send_header("Content-Encoding", encoding)
            self.send_header("Cache-Control", "no-cache, must-revalidate")
            self.send_header("Content-Security-Policy", CSP)
            self.send_header("X-Content-Type-Options", "nosniff")
            self.send_header("Referrer-Policy", "no-referrer")
            self.send_header("X-Preview-Revision", release.name.split("-")[0])
            self.end_headers()
            if self.command == "GET":
                shutil.copyfileobj(source, self.wfile)

    do_HEAD = do_GET


class Site(ThreadingHTTPServer):
    # Defer the TLS handshake to the request thread so idle Chrome connections
    # cannot block the accept loop while it is prefetching the framework.
    request_queue_size = 32

    def __init__(self, address, current, cert, key, interface=None):
        self.current = current
        self.releases = current.parent.resolve(strict=True) / "releases"
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(cert, key)
        super().__init__(address, Handler, bind_and_activate=False)
        try:
            if interface:
                self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_BINDTODEVICE, interface.encode() + b"\0")
            self.server_bind()
            self.socket = context.wrap_socket(self.socket, server_side=True, do_handshake_on_connect=False)
            self.server_activate()
        except BaseException:
            self.server_close()
            raise

    def handle_error(self, request, client_address):
        if not isinstance(sys.exception(), (ConnectionError, TimeoutError, ssl.SSLError)):
            print("Static request failed", file=sys.stderr)

    def get_request(self):
        client, address = super().get_request()
        client.settimeout(15)
        return client, address


if __name__ == "__main__":
    ip, port, interface = sys.argv[1:]
    credentials = Path(os.environ["CREDENTIALS_DIRECTORY"])
    with Site((ip, int(port)), Path("current"), credentials / "cert.pem",
              credentials / "key.pem", interface) as server:
        address = os.environ["NOTIFY_SOCKET"]
        if address.startswith("@"):
            address = "\0" + address[1:]
        with socket.socket(socket.AF_UNIX, socket.SOCK_DGRAM) as notify:
            notify.sendto(b"READY=1", address)
        server.serve_forever()
