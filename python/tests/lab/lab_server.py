"""The lab's fixture server (lab/server.mjs), in Python so the test run
owns it: static files from lab/fixtures, the dynamic routes the network
cases need, and a WebSocket echo. It listens on 127.0.0.1 on a free port;
`localhost` on the same port is a second origin of it."""

from __future__ import annotations

import base64
import hashlib
import json
import os
import struct
import tempfile
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from typing import List, Optional, Tuple

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", "..", "..", "lab", "fixtures"))

TYPES = {
    ".html": "text/html; charset=utf-8",
    ".js": "text/javascript",
    ".css": "text/css",
    ".json": "application/json",
    ".png": "image/png",
    ".svg": "image/svg+xml",
    ".txt": "text/plain",
}


class _Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"

    def log_message(self, format: str, *args: object) -> None:  # noqa: A002 - the stdlib's name
        pass

    def _respond(self, status: int, headers: List[Tuple[str, str]], body: bytes) -> None:
        self.send_response_only(status)
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Connection", "close")
        for k, v in headers:
            self.send_header(k, v)
        self.end_headers()
        if self.command != "HEAD":
            self.wfile.write(body)
        self.close_connection = True

    def _json(self, v: object) -> None:
        self._respond(200, [("content-type", "application/json"), ("access-control-allow-origin", "*")], json.dumps(v).encode())

    def _header(self, name: str) -> Optional[str]:
        return self.headers.get(name)

    def _serve(self) -> None:
        length = int(self._header("content-length") or 0)
        if length:
            self.rfile.read(length)
        if (self._header("upgrade") or "").lower() == "websocket":
            return self._websocket()
        path = self.path.split("?")[0].split("#")[0]
        if path == "/api/items":
            return self._json({"items": ["alpha", "bravo", "charlie"]})
        if path == "/api/echo-headers":
            return self._json({k.lower(): v for k, v in self.headers.items()})
        if path == "/api/slow":
            time.sleep(0.8)
            return self._json({"slow": True})
        if path == "/redirect":
            return self._respond(302, [("location", "/redirect-2")], b"")
        if path == "/redirect-2":
            return self._respond(301, [("location", "/network/landed.html")], b"")
        if path == "/set-cookie":
            return self._respond(200, [("set-cookie", "lab=1; Path=/"), ("content-type", "text/plain")], b"ok")
        if path == "/cookies":
            return self._json({"cookie": self._header("cookie") or ""})
        if path == "/download-file":
            return self._respond(
                200,
                [("content-type", "text/plain"), ("content-disposition", 'attachment; filename="report.txt"')],
                b"lab report",
            )
        if path == "/basic-auth":
            want = "Basic " + base64.b64encode(b"lab:secret").decode()
            if self._header("authorization") != want:
                return self._respond(401, [("www-authenticate", 'Basic realm="lab"'), ("content-type", "text/plain")], b"no")
            return self._respond(200, [("content-type", "text/html")], b'<!doctype html><title>auth</title><p id="who">signed in</p>')
        rel = path.lstrip("/")
        if ".." in rel.split("/"):
            return self._respond(403, [], b"")
        file = os.path.join(ROOT, rel)
        if os.path.isdir(file):
            file = os.path.join(file, "index.html")
        try:
            with open(file, "rb") as f:
                body = f.read()
        except OSError:
            return self._respond(404, [("content-type", "text/plain")], b"not found")
        ctype = TYPES.get(os.path.splitext(file)[1], "application/octet-stream")
        self._respond(200, [("content-type", ctype)], body)

    do_GET = _serve
    do_POST = _serve
    do_PUT = _serve
    do_PATCH = _serve
    do_DELETE = _serve
    do_HEAD = _serve

    def _websocket(self) -> None:
        """A minimal WebSocket echo server (RFC 6455): text frames come back as `echo:<text>`."""
        key = self._header("sec-websocket-key") or ""
        accept = base64.b64encode(hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode()).digest()).decode()
        self.wfile.write(
            f"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n".encode()
        )
        self.wfile.flush()
        self.close_connection = True

        def send(op: int, data: bytes) -> None:
            head = bytes([0x80 | op, len(data)]) if len(data) < 126 else bytes([0x80 | op, 126]) + struct.pack(">H", len(data))
            self.wfile.write(head + data)
            self.wfile.flush()

        def read(n: int) -> bytes:
            data = self.rfile.read(n)
            if len(data) < n:
                raise EOFError
            return data

        try:
            while True:
                head = read(2)
                op = head[0] & 15
                ln = head[1] & 127
                if ln == 126:
                    (ln,) = struct.unpack(">H", read(2))
                elif ln == 127:
                    (ln,) = struct.unpack(">Q", read(8))
                mask = read(4)
                data = bytes(b ^ mask[i % 4] for i, b in enumerate(read(ln)))
                if op == 8:
                    send(8, data[:2])
                    return
                if op == 1:
                    send(1, b"echo:" + data)
        except (EOFError, OSError):
            return


class _Server(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = True

    def handle_error(self, request: object, client_address: object) -> None:
        # A client that hangs up mid-response (an aborted fetch) is not a failure.
        pass


_origin: Optional[str] = None
_lock = threading.Lock()


def temp_file(name: str, contents: bytes) -> str:
    """A file in a fresh temporary directory."""
    path = os.path.join(tempfile.mkdtemp(prefix="lab-"), name)
    with open(path, "wb") as f:
        f.write(contents)
    return path


def temp_dir(name: str) -> str:
    """A fresh temporary directory."""
    return tempfile.mkdtemp(prefix=f"{name}-")


def origin() -> str:
    """The server's origin, e.g. `http://127.0.0.1:53211`, started once per test run."""
    global _origin
    with _lock:
        if _origin is None:
            srv = _Server(("127.0.0.1", 0), _Handler)
            threading.Thread(target=srv.serve_forever, name="lab-server", daemon=True).start()
            _origin = f"http://127.0.0.1:{srv.server_address[1]}"
        return _origin
