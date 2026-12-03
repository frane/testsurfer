"""The line protocol to the vibesurfer daemon.

A request is one line; a response is optional `? warning` lines, an
envelope (`@<token>` or `! CODE args`), body lines, and a blank line.
A connection carries one request at a time, so calls take a connection
from a pool: a call the daemon blocks on (a locator wait) never holds up
the others, and calls a test makes one after another still run in order.
"""

from __future__ import annotations

import os
import socket
import sys
import threading
from typing import Dict, List, Optional, Tuple

from . import _errors as errors

# How long a request may go unanswered: above the daemon's own 60 s cap
# on any wait, so a timeout here means the daemon is stuck.
REQUEST_TIMEOUT = 70.0


def escape_wire(s: str) -> str:
    """Backslash-escape what would break the line framing or a quoted span."""
    if not any(c in s for c in '\\"\n\r\t'):
        return s
    out = []
    for c in s:
        if c == "\\":
            out.append("\\\\")
        elif c == '"':
            out.append('\\"')
        elif c == "\n":
            out.append("\\n")
        elif c == "\r":
            out.append("\\r")
        elif c == "\t":
            out.append("\\t")
        else:
            out.append(c)
    return "".join(out)


def quote_arg(escaped: str) -> str:
    """Quote an escaped value that is empty or holds a space or tab."""
    if escaped == "" or " " in escaped or "\t" in escaped:
        return f'"{escaped}"'
    return escaped


class Request:
    """One request line: `<primitive> [arg]... [--flag[=value]]...`.
    Flags go out sorted by name, as the Rust client sends them."""

    def __init__(self, primitive: str) -> None:
        self.primitive = primitive
        self.args: List[str] = []
        self.flags: Dict[str, Optional[str]] = {}

    def arg(self, value: object) -> "Request":
        self.args.append(str(value))
        return self

    def flag(self, name: str, value: Optional[object] = None) -> "Request":
        self.flags[name] = None if value is None else str(value)
        return self

    def encode(self) -> str:
        out = [self.primitive]
        for a in self.args:
            out.append(quote_arg(escape_wire(a)))
        for k in sorted(self.flags):
            v = self.flags[k]
            out.append(f"--{k}" if v is None else f"--{k}={quote_arg(escape_wire(v))}")
        return " ".join(out) + "\n"

    def __repr__(self) -> str:
        return self.encode().rstrip("\n")


class Response:
    """One answer from the daemon."""

    def __init__(self) -> None:
        self.token = ""
        self.warnings: List[str] = []
        self.body: List[str] = []

    def result_line(self) -> Optional[str]:
        """The JSON of a `result=` line (`vs_engine`, `vs_locate`)."""
        for line in self.body:
            if line.startswith("result="):
                return line[len("result="):]
        return None

    def after_result(self) -> List[str]:
        for i, line in enumerate(self.body):
            if line.startswith("result="):
                return self.body[i + 1:]
        return []


def split_envelope_args(s: str) -> List[str]:
    """The arguments of an error envelope: whitespace-split, `"..."` spans kept whole."""
    out: List[str] = []
    i, n = 0, len(s)
    while i < n:
        while i < n and s[i] in " \t":
            i += 1
        if i >= n:
            break
        start, quoted = i, False
        while i < n:
            c = s[i]
            if c == '"':
                quoted = not quoted
            elif c in " \t" and not quoted:
                break
            i += 1
        tok = s[start:i]
        if len(tok) >= 2 and tok.startswith('"') and tok.endswith('"'):
            tok = tok[1:-1]
        out.append(tok)
    return out


def parse_envelope(line: str) -> Tuple[str, object]:
    """`("ok", token)` or `("err", (code, args))`."""
    if line.startswith("@"):
        return "ok", line[1:]
    if line.startswith("!"):
        parts = split_envelope_args(line[1:])
        if not parts:
            raise errors.connection(f"vibesurfer sent {line!r}: error missing code")
        return "err", (parts[0], parts[1:])
    raise errors.connection(f"vibesurfer sent {line!r}: envelope must start with `@` or `!`")


class _Conn:
    def __init__(self, address: str) -> None:
        if sys.platform == "win32":
            self._f = open(address, "r+b", buffering=0)  # noqa: SIM115 - kept for the pool
            self._sock = None
            self._reader = self._f
        else:
            s = socket.socket(socket.AF_UNIX, socket.SOCK_STREAM)
            s.settimeout(REQUEST_TIMEOUT)
            s.connect(address)
            self._sock = s
            self._f = None
            self._reader = s.makefile("rb")

    def close(self) -> None:
        try:
            if self._sock is not None:
                self._reader.close()
                self._sock.close()
            elif self._f is not None:
                self._f.close()
        except OSError:
            pass

    def _write(self, data: bytes) -> None:
        if self._sock is not None:
            self._sock.sendall(data)
        else:
            self._f.write(data)
            self._f.flush()

    def _readline(self) -> str:
        raw = self._reader.readline()
        if not raw:
            raise errors.connection("vibesurfer daemon closed the connection")
        return raw.decode("utf-8", "replace").rstrip("\r\n")

    def round_trip(self, line: str) -> Response:
        self._write(line.encode("utf-8"))
        resp = Response()
        env: Optional[Tuple[str, object]] = None
        while True:
            text = self._readline()
            if env is None:
                if text == "":
                    continue
                if text.startswith("?"):
                    resp.warnings.append(text[1:].strip())
                    continue
                env = parse_envelope(text)
                continue
            if text == "":
                break
            resp.body.append(text)
        kind, val = env
        if kind == "ok":
            resp.token = str(val)
            return resp
        code, args = val  # type: ignore[misc]
        raise errors.daemon(code, args)


class Wire:
    """A pool of connections to one daemon. Safe to use from any thread."""

    def __init__(self, address: str) -> None:
        self.address = address
        self._idle: List[_Conn] = []
        self._lock = threading.Lock()

    def call(self, req: Request) -> Response:
        """Send `req` and wait for its answer. An error envelope raises a `daemon` error."""
        line = req.encode()
        with self._lock:
            conn = self._idle.pop() if self._idle else None
        if conn is None:
            try:
                conn = _Conn(self.address)
            except OSError as e:
                raise errors.connection(f"vibesurfer daemon: {e}") from None
        try:
            resp = conn.round_trip(line)
        except errors.Error as e:
            if e.kind == errors.DAEMON:
                # An error envelope leaves the connection usable.
                with self._lock:
                    self._idle.append(conn)
            else:
                conn.close()
            raise
        except socket.timeout:
            conn.close()
            raise errors.connection(
                f"vibesurfer daemon did not answer {req.primitive} within {int(REQUEST_TIMEOUT)}s"
            ) from None
        except OSError as e:
            # Anything else may leave half a response on it: drop it.
            conn.close()
            raise errors.connection(f"vibesurfer daemon: {e}") from None
        with self._lock:
            self._idle.append(conn)
        return resp

    def close(self) -> None:
        with self._lock:
            idle, self._idle = self._idle, []
        for c in idle:
            c.close()

    @staticmethod
    def reachable(address: str) -> bool:
        try:
            _Conn(address).close()
            return True
        except OSError:
            return False


def default_address() -> Optional[str]:
    """The daemon's socket path on Unix: `$HOME/.vibesurfer/daemon.sock`.
    On Windows the pipe name is a hash of the socket path; only `vs socket` knows it."""
    if sys.platform == "win32":
        return None
    home = os.environ.get("HOME")
    if not home:
        return None
    return os.path.join(home, ".vibesurfer", "daemon.sock")
