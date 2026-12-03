"""Network: the requests and responses a context's pages make, and
routes that answer them. Every request passes vibesurfer's proxy (an
intercepting session); while a route is set, the proxy holds each
request until a handler (or, with none matching, testsurfer) decides."""

from __future__ import annotations

import base64
import json
import re
import threading
from typing import Any, Callable, Dict, List, Optional, Tuple, Union

from . import _errors as errors
from ._query import TextLike, TextMatch, text_match
from ._serialize import dumps
from ._wire import Request as WireRequest
from ._wire import Wire

Headers = Dict[str, str]


def b64(data: bytes) -> str:
    return base64.b64encode(data).decode("ascii")


def unb64(s: str) -> bytes:
    try:
        return base64.b64decode(s.strip())
    except (ValueError, TypeError):
        return b""


def _bytes(v: Union[str, bytes, None]) -> Optional[bytes]:
    if v is None:
        return None
    return v.encode("utf-8") if isinstance(v, str) else bytes(v)


class Request:
    """A request a page made (any kind: documents, scripts, images, fetch, XHR)."""

    def __init__(
        self,
        id: int,
        url: str,
        method: str,
        headers: Headers,
        post_data: Optional[bytes],
        resource_type: str,
        navigation: bool,
        main_frame: bool,
        wire: Wire,
        session_id: str,
    ) -> None:
        self._id = id
        self._url = url
        self._method = method
        self._headers = headers
        self._post_data = post_data
        self._resource_type = resource_type
        self._navigation = navigation
        self._main_frame = main_frame
        self._response: Optional[Response] = None
        self._failure: Optional[str] = None
        self._redirected_from: Optional[Request] = None
        self._redirected_to: Optional[Request] = None
        self._wire = wire
        self._session_id = session_id
        self._lock = threading.Lock()

    def __repr__(self) -> str:
        return f"<Request {self._method} {self._url}>"

    @property
    def url(self) -> str:
        return self._url

    @property
    def method(self) -> str:
        return self._method

    @property
    def headers(self) -> Headers:
        """Lowercase names; a repeated header's values joined by `, `."""
        return dict(self._headers)

    def all_headers(self) -> Headers:
        return dict(self._headers)

    def header_value(self, name: str) -> Optional[str]:
        return self._headers.get(name.lower())

    @property
    def post_data(self) -> Optional[str]:
        """The request body, as text."""
        if self._post_data is None:
            return None
        return self._post_data.decode("utf-8", "replace")

    @property
    def post_data_buffer(self) -> Optional[bytes]:
        return self._post_data

    @property
    def post_data_json(self) -> Any:
        text = self.post_data
        return None if text is None else json.loads(text)

    @property
    def resource_type(self) -> str:
        """`document`, `script`, `stylesheet`, `image`, `font`, `media`, `fetch`, `websocket`, `manifest` or `other`."""
        return self._resource_type

    def is_navigation_request(self) -> bool:
        return self._navigation

    def response(self) -> Optional["Response"]:
        """The response, once it arrived."""
        return self._response

    @property
    def failure(self) -> Optional[str]:
        """Why the request failed (`net::ERR_...` or the route's abort reason)."""
        return self._failure

    @property
    def redirected_from(self) -> Optional["Request"]:
        """The request whose redirect led to this one."""
        return self._redirected_from

    @property
    def redirected_to(self) -> Optional["Request"]:
        """The request this one redirected to."""
        return self._redirected_to


class Response:
    """A response to a request."""

    def __init__(
        self,
        id: int,
        url: str,
        status: int,
        status_text: str,
        headers: Headers,
        request: Request,
        body: Optional[bytes] = None,
        from_service_worker: bool = False,
    ) -> None:
        self._id = id
        self._url = url
        self._status = status
        self._status_text = status_text
        self._headers = headers
        self._request = request
        self._body = body
        self._from_service_worker = from_service_worker

    def __repr__(self) -> str:
        return f"<Response {self._status} {self._url}>"

    @property
    def url(self) -> str:
        return self._url

    @property
    def status(self) -> int:
        return self._status

    @property
    def status_text(self) -> str:
        return self._status_text

    @property
    def ok(self) -> bool:
        """Status in the 2xx range."""
        return 200 <= self._status < 300

    @property
    def headers(self) -> Headers:
        return dict(self._headers)

    def all_headers(self) -> Headers:
        return dict(self._headers)

    def header_value(self, name: str) -> Optional[str]:
        return self._headers.get(name.lower())

    @property
    def from_service_worker(self) -> bool:
        """A service worker built or took the response."""
        return self._from_service_worker

    @property
    def request(self) -> Request:
        return self._request

    def body(self) -> bytes:
        """The body, as the proxy delivered it."""
        if self._body is not None:
            return self._body
        r = self._request
        resp = r._wire.call(WireRequest("vs_net_body").arg(self._id).flag("session", r._session_id))
        for line in resp.body:
            if line.startswith("body "):
                return unb64(line[5:])
        return b""

    def text(self) -> str:
        return self.body().decode("utf-8", "replace")

    def json(self) -> Any:
        try:
            return json.loads(self.body())
        except ValueError as e:
            raise errors.usage(f"response.json: {e}") from None


def header_lines(h: Headers) -> str:
    return "\n".join(f"{k}: {v}" for k, v in sorted(h.items()))


def _lower_headers(h: Optional[Dict[str, str]]) -> Optional[Headers]:
    if h is None:
        return None
    return {k.lower(): str(v) for k, v in h.items()}


class Overrides:
    """Changes `continue_` or `fallback` make to a request."""

    __slots__ = ("url", "method", "headers", "post_data")

    def __init__(self, url: Optional[str] = None, method: Optional[str] = None, headers: Optional[Headers] = None, post_data: Optional[bytes] = None) -> None:
        self.url = url
        self.method = method
        self.headers = headers
        self.post_data = post_data

    def copy(self) -> "Overrides":
        return Overrides(self.url, self.method, None if self.headers is None else dict(self.headers), self.post_data)

    def over(self, base: "Overrides") -> "Overrides":
        return Overrides(
            self.url if self.url is not None else base.url,
            self.method if self.method is not None else base.method,
            self.headers if self.headers is not None else base.headers,
            self.post_data if self.post_data is not None else base.post_data,
        )


PENDING, DECIDED, FELL_BACK = "pending", "decided", "fell_back"


class Route:
    """A held request a route handler decides: fulfill, continue, abort, or fall back."""

    def __init__(self, request: Request, fallthrough: Overrides) -> None:
        self._request = request
        self._state = PENDING
        self._fallthrough = fallthrough
        self._lock = threading.Lock()

    @property
    def request(self) -> Request:
        return self._request

    def _take(self) -> None:
        with self._lock:
            if self._state != PENDING:
                raise errors.usage("Route is already handled!")
            self._state = DECIDED

    def _call(self, primitive: str) -> WireRequest:
        r = self._request
        return WireRequest(primitive).arg(r._id).flag("session", r._session_id)

    @staticmethod
    def _with_overrides(req: WireRequest, o: Overrides) -> WireRequest:
        if o.url is not None:
            req.flag("url", o.url)
        if o.method is not None:
            req.flag("method", o.method)
        if o.headers is not None:
            req.flag("headers", header_lines(o.headers))
        if o.post_data is not None:
            req.flag("body-b64", b64(o.post_data))
        return req

    def _merged(self, url, method, headers, post_data) -> Overrides:
        o = Overrides(url, method, _lower_headers(headers), _bytes(post_data) if not isinstance(post_data, (dict, list)) else dumps(post_data).encode())
        return o.over(self._fallthrough)

    def fulfill(
        self,
        status: Optional[int] = None,
        headers: Optional[Dict[str, str]] = None,
        body: Union[str, bytes, None] = None,
        json: Any = None,
        path: Optional[str] = None,
        content_type: Optional[str] = None,
        response: Any = None,
    ) -> None:
        """Answer with this response; the request never reaches the network.
        `response` (from `route.fetch`) supplies the status, headers and body
        that the other arguments do not override."""
        self._take()
        h: Headers = {}
        data = b""
        code = 200
        if response is not None:
            h = {k: v for k, v in response.headers.items() if k not in ("content-length", "content-encoding", "transfer-encoding")}
            data = response.body()
            code = response.status
        if headers is not None:
            h = _lower_headers(headers) or {}
        if status is not None:
            code = status
        if json is not None:
            data = dumps(json).encode("utf-8")
            if content_type is None and "content-type" not in h:
                content_type = "application/json"
        elif path is not None:
            with open(path, "rb") as f:
                data = f.read()
            if content_type is None and "content-type" not in h:
                content_type = _mime_of(path)
        elif body is not None:
            data = _bytes(body) or b""
        if content_type is not None:
            h["content-type"] = content_type
        req = self._call("vs_net_fulfill").flag("status", code)
        if h:
            req.flag("headers", header_lines(h))
        if data:
            req.flag("body-b64", b64(data))
        self._request._wire.call(req)

    def continue_(
        self,
        url: Optional[str] = None,
        method: Optional[str] = None,
        headers: Optional[Dict[str, str]] = None,
        post_data: Union[str, bytes, None] = None,
    ) -> None:
        """Send the request on, with the given changes."""
        self._take()
        o = self._merged(url, method, headers, post_data)
        self._request._wire.call(self._with_overrides(self._call("vs_net_continue"), o))

    def abort(self, error_code: Optional[str] = None) -> None:
        """Fail the request (`failed` by default, or e.g. `connectionrefused`)."""
        self._take()
        code = error_code or "failed"
        self._request._failure = code
        self._request._wire.call(self._call("vs_net_abort").flag("error", code))

    def fallback(
        self,
        url: Optional[str] = None,
        method: Optional[str] = None,
        headers: Optional[Dict[str, str]] = None,
        post_data: Union[str, bytes, None] = None,
    ) -> None:
        """Let the next matching handler decide, or the network; the changes carry over."""
        with self._lock:
            if self._state != PENDING:
                raise errors.usage("Route is already handled!")
            self._state = FELL_BACK
        self._fallthrough = self._merged(url, method, headers, post_data)

    def fetch(
        self,
        url: Optional[str] = None,
        method: Optional[str] = None,
        headers: Optional[Dict[str, str]] = None,
        post_data: Union[str, bytes, None] = None,
    ) -> Response:
        """Perform the request (with the changes) and return its response,
        without delivering it: the handler then fulfills with it, or changes it."""
        o = self._merged(url, method, headers, post_data)
        resp = self._request._wire.call(self._with_overrides(self._call("vs_net_fetch"), o))
        parsed = parse_response_block(resp.body)
        body = b""
        for line in resp.body:
            if line.startswith("body "):
                body = unb64(line[5:])
                break
        return Response(self._request._id, parsed["url"], parsed["status"], parsed["status_text"], parsed["headers"], self._request, body)


def parse_response_block(lines: List[str]) -> Dict[str, Any]:
    """A response block: `res <id> <status> <url> <reason>` and `h` lines."""
    out: Dict[str, Any] = {"id": 0, "status": 0, "url": "", "status_text": "", "headers": {}}
    for line in lines:
        if line.startswith("res "):
            parts = line[4:].split(" ", 3)
            out["id"] = _int(parts[0] if parts else "")
            out["status"] = _int(parts[1] if len(parts) > 1 else "")
            out["url"] = parts[2] if len(parts) > 2 else ""
            out["status_text"] = parts[3] if len(parts) > 3 else ""
        elif line.startswith("h "):
            add_header(out["headers"], line[2:])
    return out


def add_header(headers: Headers, line: str) -> None:
    k, sep, v = line.partition(": ")
    if not sep:
        k, v = line, ""
    k = k.lower()
    if k in headers:
        headers[k] = headers[k] + ", " + v
    else:
        headers[k] = v


def _int(s: str) -> int:
    try:
        return int(s)
    except ValueError:
        return 0


def _field(parts: List[str], key: str) -> Optional[str]:
    for p in parts:
        if p.startswith(key + "="):
            return p[len(key) + 1:]
    return None


def parse_stream(lines: List[str]) -> List[Tuple[str, Dict[str, Any]]]:
    """Split a `vs_net_poll` body into events (vibesurfer PRIMITIVES.md 19b)."""
    out: List[Tuple[str, Dict[str, Any]]] = []
    for line in lines:
        if line.startswith("h "):
            if out and out[-1][0] in ("req", "res"):
                add_header(out[-1][1]["headers"], line[2:])
            continue
        if line.startswith("body "):
            if out and out[-1][0] == "req":
                out[-1][1]["body"] = unb64(line[5:])
            continue
        parts = line.split(" ")

        def num(i: int) -> int:
            return _int(parts[i]) if i < len(parts) else 0

        def text(i: int) -> str:
            return parts[i] if i < len(parts) else ""

        def utf(i: int) -> str:
            return unb64(text(i)).decode("utf-8", "replace")

        kind = parts[0] if parts else ""
        if kind == "req":
            ev = {
                "id": num(1),
                "method": text(2),
                "url": text(3),
                "kind": _field(parts, "type") or "other",
                "nav": _field(parts, "nav") == "1",
                "main_frame": _field(parts, "frame") != "sub",
                "headers": {},
                "body": None,
            }
        elif kind == "res":
            ev = {"id": num(1), "status": num(2), "url": text(3), "reason": " ".join(parts[4:]), "headers": {}}
        elif kind == "fin":
            ev = {"id": num(1)}
        elif kind == "fail":
            ev = {"id": num(1), "error": " ".join(parts[2:])}
        elif kind == "page":
            ev = {"opener": text(1), "page": text(2), "url": text(3)}
        elif kind in ("close", "crash"):
            ev = {"page": text(1)}
        elif kind == "dialog":
            ev = {"page": text(1), "id": num(2), "kind": text(3), "message": utf(4), "default": utf(5)}
        elif kind == "ev":
            try:
                events = json.loads(unb64(text(2)) or b"[]")
            except ValueError:
                events = []
            ev = {"page": text(1), "events": events if isinstance(events, list) else []}
        elif kind == "sw":
            try:
                info = json.loads(unb64(text(1)) or b"{}")
            except ValueError:
                info = {}
            ev = {"info": info if isinstance(info, dict) else {}}
        elif kind == "download":
            err = _field(parts, "err")
            ev = {
                "page": text(1),
                "id": num(2),
                "filename": utf(3),
                "size": num(4),
                "mime": utf(5),
                "url": utf(6),
                "error": None if err is None else unb64(err).decode("utf-8", "replace"),
            }
        else:
            continue
        out.append((kind, ev))
    return out


def glob_to_regex(glob: str) -> str:
    """A Playwright URL glob as a regular expression source: `**` any
    characters, `*` any but `/`, `{a,b}` alternatives."""
    out = "^"
    i, n, in_group = 0, len(glob), False
    while i < n:
        c = glob[i]
        if c == "\\" and i + 1 < n:
            # A backslash makes the next character literal.
            i += 1
            nxt = glob[i]
            if nxt in "\\^$.|?+()[]{}*":
                out += "\\"
            out += nxt
        elif c == "*" and i + 1 < n and glob[i + 1] == "*":
            out += ".*"
            i += 1
            # `**/` also matches nothing, so `**/api` matches `/api`.
            if i + 1 < n and glob[i + 1] == "/":
                out += "/?"
                i += 1
        elif c == "*":
            out += "[^/]*"
        elif c == "{":
            in_group = True
            out += "("
        elif c == "}" and in_group:
            in_group = False
            out += ")"
        elif c == "," and in_group:
            out += "|"
        elif c in "\\^$.|?+()[]":
            out += "\\" + c
        else:
            out += c
        i += 1
    return out + "$"


URLMatch = Union[str, "re.Pattern[str]", Callable[[str], bool]]


class UrlMatcher:
    """A URL matcher for routes and waits: an exact URL, a `**` glob, a
    pattern, or a predicate taking the URL."""

    def __init__(self, m: Any, resolve: Callable[[str], str]) -> None:
        self._exact: Optional[str] = None
        self._re: Optional[re.Pattern[str]] = None
        self._fn: Optional[Callable[[str], bool]] = None
        if callable(m) and not isinstance(m, (str, re.Pattern, TextMatch)):
            self._fn = m
            return
        if isinstance(m, re.Pattern):
            self._re = m
            return
        t = text_match(m)
        if t.is_regex:
            flags = re.IGNORECASE if "i" in t.flags else 0
            try:
                self._re = re.compile(t.source or "", flags)
            except re.error as e:
                raise errors.usage(f"bad URL pattern /{t.source}/{t.flags}: {e}") from None
            return
        s = t.text or ""
        pattern = s if s.startswith("*") or "://" in s else resolve(s)
        if "*" in pattern or "{" in pattern:
            try:
                self._re = re.compile(glob_to_regex(pattern))
            except re.error as e:
                raise errors.usage(f"bad URL glob {s}: {e}") from None
        else:
            self._exact = pattern

    def matches(self, url: str) -> bool:
        if self._fn is not None:
            try:
                return bool(self._fn(url))
            except Exception:  # noqa: BLE001 - a predicate that fails does not match
                return False
        if self._exact is not None:
            return self._exact == url
        if self._re is not None:
            return self._re.search(url) is not None
        return False


def request_test(url_or_predicate: Any, resolve: Callable[[str], str]) -> Callable[[Any], bool]:
    """A test of a request or response: its URL against a matcher, or a predicate on it."""
    if callable(url_or_predicate) and not isinstance(url_or_predicate, (str, re.Pattern)):
        return url_or_predicate
    m = UrlMatcher(url_or_predicate, resolve)
    return lambda r: m.matches(r.url)


def url_test_js(matcher: TextLike, resolve: Callable[[str], str]) -> str:
    """A URL matcher as a JavaScript test of `u`: an exact URL, a glob
    (resolved against the base URL when relative), or a pattern."""
    t = text_match(matcher)
    if t.is_regex:
        return f"new RegExp({json.dumps(t.source)}, {json.dumps(t.flags)}).test(u)"
    s = t.text or ""
    pattern = s if s.startswith("*") or "://" in s else resolve(s)
    if "*" in pattern or "{" in pattern:
        return f"new RegExp({json.dumps(glob_to_regex(pattern))}).test(u)"
    return f"u === {json.dumps(pattern)}"


_MIME = {
    "txt": "text/plain",
    "html": "text/html",
    "htm": "text/html",
    "css": "text/css",
    "js": "text/javascript",
    "json": "application/json",
    "png": "image/png",
    "jpg": "image/jpeg",
    "jpeg": "image/jpeg",
    "gif": "image/gif",
    "svg": "image/svg+xml",
    "pdf": "application/pdf",
    "webp": "image/webp",
    "csv": "text/csv",
    "zip": "application/zip",
}


def _mime_of(path: str) -> str:
    """MIME type by file extension, as Playwright guesses it for a path."""
    ext = path.rsplit(".", 1)[-1].lower() if "." in path else ""
    return _MIME.get(ext, "application/octet-stream")
