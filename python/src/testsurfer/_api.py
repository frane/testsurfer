"""API requests (Playwright's `APIRequestContext`): HTTP from the daemon
(`vs_request`), which follows redirects and keeps cookies.
`page.request` and `context.request` share the context's jar with its
pages, both ways; `request.new_context()` has a jar of its own."""

from __future__ import annotations

import base64
import itertools
import json as _json
import os
from typing import TYPE_CHECKING, Any, Dict, List, Optional, Union

from . import _errors as errors
from ._net import parse_response_block
from ._serialize import dumps
from ._wire import Request

if TYPE_CHECKING:
    from ._browser import Browser
    from ._context import BrowserContext

_jar_seq = itertools.count(1)


class APIResponse:
    """A response to an API request, body included."""

    def __init__(self, status: int, status_text: str, url: str, headers: Dict[str, str], body: bytes) -> None:
        self._status = status
        self._status_text = status_text
        self._url = url
        self._headers = headers
        self._body = body

    def __repr__(self) -> str:
        return f"<APIResponse {self._status} {self._url}>"

    @property
    def status(self) -> int:
        return self._status

    @property
    def status_text(self) -> str:
        return self._status_text

    @property
    def ok(self) -> bool:
        """2xx."""
        return 200 <= self._status < 300

    @property
    def url(self) -> str:
        """The URL that answered, after redirects."""
        return self._url

    @property
    def headers(self) -> Dict[str, str]:
        return dict(self._headers)

    def body(self) -> bytes:
        return self._body

    def text(self) -> str:
        return self._body.decode("utf-8", "replace")

    def json(self) -> Any:
        try:
            return _json.loads(self._body)
        except ValueError as e:
            raise errors.usage(f"apiResponse.json: {e}") from None

    def dispose(self) -> None:
        """The body is already in hand; nothing to release."""


def _percent(s: str) -> str:
    out = []
    for b in s.encode("utf-8"):
        c = chr(b)
        if c.isascii() and (c.isalnum() or c in "-_.~"):
            out.append(c)
        elif c == " ":
            out.append("+")
        else:
            out.append(f"%{b:02X}")
    return "".join(out)


class APIRequestContext:
    """Sends API requests."""

    def __init__(
        self,
        browser: "Browser",
        context: Optional["BrowserContext"],
        jar: Optional[str],
        base_url: Optional[str],
        extra_headers: Optional[Dict[str, str]] = None,
        owns_browser: bool = False,
    ) -> None:
        self._browser = browser
        # The context's jar, through one of its pages; or a jar in the
        # daemon, by name, dropped with the request context.
        self._context = context
        self._jar = jar
        self._base_url = base_url
        self._extra_headers = dict(extra_headers or {})
        self._owns_browser = owns_browser

    def __enter__(self) -> "APIRequestContext":
        return self

    def __exit__(self, *exc: Any) -> None:
        self.dispose()

    def fetch(
        self,
        url: str,
        method: Optional[str] = None,
        params: Optional[Dict[str, Any]] = None,
        headers: Optional[Dict[str, str]] = None,
        data: Union[str, bytes, Dict[str, Any], List[Any], None] = None,
        form: Optional[Dict[str, Any]] = None,
        max_redirects: Optional[int] = None,
        **_: Any,
    ) -> APIResponse:
        """Send a request (GET unless `method` says otherwise). `data` is a raw
        body, or JSON for a dict or list; `form` is URL-encoded."""
        from ._urls import resolve_against

        url = resolve_against(self._base_url, url)
        if params:
            q = "&".join(f"{_percent(str(k))}={_percent(str(v))}" for k, v in params.items())
            url += ("&" if "?" in url else "?") + q
        hs: List[List[str]] = [[k, v] for k, v in self._extra_headers.items()]
        body: Optional[bytes] = None
        if isinstance(data, (dict, list)):
            hs.append(["content-type", "application/json"])
            body = dumps(data).encode("utf-8")
        elif data is not None:
            body = data.encode("utf-8") if isinstance(data, str) else bytes(data)
        elif form:
            hs.append(["content-type", "application/x-www-form-urlencoded"])
            body = "&".join(f"{_percent(str(k))}={_percent(str(v))}" for k, v in form.items()).encode("utf-8")
        for k, v in (headers or {}).items():
            hs = [h for h in hs if h[0].lower() != k.lower()]
            hs.append([k, str(v)])
        spec: Dict[str, Any] = {"method": (method or "GET").upper(), "url": url, "headers": hs}
        if body is not None:
            spec["body"] = base64.b64encode(body).decode("ascii")
        if max_redirects is not None:
            spec["maxRedirects"] = max_redirects
        req = Request("vs_request").arg("fetch").arg(base64.b64encode(dumps(spec).encode("utf-8")).decode("ascii"))
        if self._context is not None:
            req.flag("session", self._context._session_id).flag("page", self._context._jar_page())
        else:
            req.flag("session", self._browser._session_id).flag("jar", self._jar)
        resp = self._browser._wire.call(req)
        block = parse_response_block(resp.body)
        raw = next((ln[5:] for ln in resp.body if ln.startswith("body ")), "")
        try:
            data_bytes = base64.b64decode(raw.strip()) if raw else b""
        except ValueError:
            data_bytes = b""
        return APIResponse(block["status"], block["status_text"], block["url"], block["headers"], data_bytes)

    def get(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="GET", **kw)

    def head(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="HEAD", **kw)

    def post(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="POST", **kw)

    def put(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="PUT", **kw)

    def patch(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="PATCH", **kw)

    def delete(self, url: str, **kw: Any) -> APIResponse:
        return self.fetch(url, method="DELETE", **kw)

    def storage_state(self, path: Optional[Union[str, "os.PathLike[str]"]] = None) -> Dict[str, Any]:
        """The jar's cookies (a request context has no storage of its own)."""
        if self._context is not None:
            cookies = self._context.cookies()
        else:
            resp = self._browser._wire.call(Request("vs_request").arg("jar").arg(self._jar).arg("list"))
            cookies = jar_cookies(resp.body[0] if resp.body else "[]")
        state = {"cookies": cookies, "origins": []}
        if path is not None:
            from ._storage import save

            save(state, path)
        return state

    def dispose(self, reason: Optional[str] = None) -> None:
        """Drop the jar (and the browser `request.new_context` launched)."""
        if self._context is None and self._jar is not None:
            try:
                self._browser._wire.call(Request("vs_request").arg("jar").arg(self._jar).arg("drop"))
            except errors.Error:
                pass
        if self._owns_browser:
            self._browser.close()


def _same_site(v: Any) -> str:
    s = str(v or "").lower()
    return "Strict" if s == "strict" else "Lax" if s == "lax" else "None"


def jar_cookies(text: str) -> List[Dict[str, Any]]:
    """The daemon's jar JSON (`vs_cookies`' shape) as cookies."""
    try:
        rows = _json.loads(text)
    except ValueError:
        rows = []
    out = []
    for c in rows if isinstance(rows, list) else []:
        out.append(
            {
                "name": c.get("name", ""),
                "value": c.get("value", ""),
                "domain": c.get("domain", ""),
                "path": c.get("path") or "/",
                "expires": c.get("expires_unix") if c.get("expires_unix") is not None else -1,
                "httpOnly": bool(c.get("http_only")),
                "secure": bool(c.get("secure")),
                "sameSite": _same_site(c.get("same_site")),
            }
        )
    return out


class APIRequest:
    """`request.new_context()`: API requests with a jar of their own."""

    def new_context(
        self,
        base_url: Optional[str] = None,
        extra_http_headers: Optional[Dict[str, str]] = None,
        storage_state: Union[Dict[str, Any], str, "os.PathLike[str]", None] = None,
        **_: Any,
    ) -> APIRequestContext:
        from ._browser import Browser
        from ._storage import load

        browser = Browser.launch(base_url=base_url)
        name = f"api-{os.getpid()}-{next(_jar_seq)}"
        ctx = APIRequestContext(browser, None, name, base_url, extra_http_headers, owns_browser=True)
        if storage_state is not None:
            state = storage_state if isinstance(storage_state, dict) else load(storage_state)
            wire_rows = [
                {
                    "name": c["name"],
                    "value": c["value"],
                    "domain": c["domain"],
                    "path": c.get("path", "/"),
                    "expires_unix": c["expires"] if c.get("expires", -1) > 0 else None,
                    "secure": bool(c.get("secure")),
                    "http_only": bool(c.get("httpOnly")),
                    "same_site": c.get("sameSite", "Lax"),
                }
                for c in state.get("cookies") or []
            ]
            arg = base64.b64encode(dumps(wire_rows).encode("utf-8")).decode("ascii")
            browser._wire.call(Request("vs_request").arg("jar").arg(name).arg("set").arg(arg))
        return ctx


request = APIRequest()
