"""BrowserContext: a session with its own cookie and storage jar."""

from __future__ import annotations

import base64
import os
import threading
import time
from typing import TYPE_CHECKING, Any, Callable, Dict, List, Optional, Sequence, Tuple, Union

from . import _errors as errors
from . import _events as events
from ._emulation import credentials_json, emulate, geolocation_json, initial
from ._net import UrlMatcher
from ._serialize import dumps
from ._wire import Request

if TYPE_CHECKING:
    from ._browser import Browser
    from ._events import EventContextManager
    from ._page import Page


def _url_parts(url: str) -> Optional[Tuple[str, str, str]]:
    """The scheme, lowercase host and path of a URL."""
    if "://" not in url:
        return None
    scheme, rest = url.split("://", 1)
    end = len(rest)
    for c in "/?#":
        i = rest.find(c)
        if 0 <= i < end:
            end = i
    authority = rest[:end]
    host = authority.rsplit("@", 1)[-1]
    if host.startswith("["):
        host = host[: host.find("]") + 1] if "]" in host else host
    else:
        host = host.split(":")[0]
    tail = rest[end:]
    cut = len(tail)
    for c in "?#":
        i = tail.find(c)
        if 0 <= i < cut:
            cut = i
    path = tail[:cut] or "/"
    return scheme.lower(), host.lower(), path


def _to_wire(c: Dict[str, Any]) -> Dict[str, Any]:
    parts = _url_parts(c["url"]) if c.get("url") else None
    domain = c.get("domain") or (parts[1] if parts else None)
    if domain is None:
        raise errors.usage("browserContext.addCookies: a cookie needs url or domain")
    path = c.get("path")
    if path is None:
        path = parts[2][: parts[2].rfind("/") + 1] if parts and "/" in parts[2] else "/"
    secure = c.get("secure")
    if secure is None:
        secure = bool(parts and parts[0] == "https")
    out: Dict[str, Any] = {"name": c["name"], "value": c["value"], "domain": domain, "path": path}
    exp = c.get("expires")
    if exp is not None and exp > 0:
        out["expires_unix"] = int(exp)
    out["secure"] = bool(secure)
    out["http_only"] = bool(c.get("httpOnly", c.get("http_only", False)))
    ss = c.get("sameSite", c.get("same_site"))
    if ss is not None:
        out["same_site"] = ss
    return out


def _from_wire(c: Dict[str, Any]) -> Dict[str, Any]:
    ss = str(c.get("same_site") or "").lower()
    return {
        "name": c.get("name", ""),
        "value": c.get("value", ""),
        "domain": c.get("domain", ""),
        "path": c.get("path") or "/",
        "expires": c["expires_unix"] if c.get("expires_unix") is not None else -1,
        "httpOnly": bool(c.get("http_only")),
        "secure": bool(c.get("secure")),
        "sameSite": "Strict" if ss == "strict" else "Lax" if ss == "lax" else "None",
    }


def _goes_with(c: Dict[str, Any], url: str) -> bool:
    """Whether `c` goes with a request to `url` (RFC 6265 domain, path and secure rules)."""
    parts = _url_parts(url)
    if parts is None:
        return False
    scheme, host, path = parts
    d = c["domain"].lower()
    domain_ok = (host == d[1:] or host.endswith(d)) if d.startswith(".") else host == d
    cp = c["path"]
    path_ok = path == cp or (path.startswith(cp) and (cp.endswith("/") or path[len(cp):].startswith("/")))
    loopback = host in ("localhost", "127.0.0.1", "[::1]")
    now = int(time.time())
    expired = c["expires"] > 0 and c["expires"] < now
    return domain_ok and path_ok and not (c["secure"] and scheme != "https" and not loopback) and not expired


class BrowserContext:
    """A set of pages sharing cookies and storage."""

    def __init__(self, browser: "Browser", session_id: str, own: bool, events_on: bool, options: Dict[str, Any]) -> None:
        o = browser._options
        self._browser = browser
        self._session_id = session_id
        # Opened for this context, so closing it closes the session.
        self._own = own
        # Events and routes work (an intercepting session with page events).
        self._events_on = events_on
        self._pages: List["Page"] = []
        self._pages_lock = threading.Lock()
        self._hub = events.Hub()
        self._closed = False
        # Document-start scripts every page of the context gets.
        self._init_scripts: List[str] = []
        # Permissions granted so far (`grant_permissions` adds to them).
        self._granted: List[str] = list(options.get("permissions") or [])
        self._record_video: Optional[Dict[str, Any]] = None
        if options.get("record_video_dir") is not None:
            size = options.get("record_video_size") or {}
            self._record_video = {"dir": os.fspath(options["record_video_dir"]), "width": size.get("width")}
        self._recording_har = False
        self._timeouts = dict(o["timeouts"])
        self._base_url = options.get("base_url") or o["base_url"]
        vp = options.get("viewport", "unset")
        if vp == "unset":
            self._viewport = o["viewport"]
        elif vp is None:
            self._viewport = None
        else:
            self._viewport = (int(vp["width"]), int(vp["height"]))
        self._dpr = float(options.get("device_scale_factor") or o["device_scale_factor"])

    def __repr__(self) -> str:
        return f"<BrowserContext session={self._session_id}>"

    def __enter__(self) -> "BrowserContext":
        return self

    def __exit__(self, *exc: Any) -> None:
        self.close()

    @classmethod
    def _open(cls, browser: "Browser", options: Dict[str, Any]) -> "BrowserContext":
        isolated = options.get("isolated", True)
        intercept = options.get("intercept", True) and isolated
        req = Request("vs_session_open")
        if isolated:
            req.flag("isolated")
        if intercept:
            # Popups open as their own pages, and page events reach the
            # same stream as the network's.
            req.flag("intercept").flag("popups").flag("events")
            if options.get("ignore_https_errors"):
                req.flag("ignore-https-errors")
        resp = browser._wire.call(req)
        if not resp.body:
            raise errors.connection("vs_session_open returned no session id")
        ctx = cls(browser, resp.body[0], True, intercept, options)
        if intercept:
            events.start(ctx)
        emulate(ctx, initial(options))
        state = options.get("storage_state")
        if state is not None:
            from ._storage import apply_storage_state, load

            apply_storage_state(ctx, state if isinstance(state, dict) else load(state))
        if options.get("record_har_path") is not None:
            ctx._start_har(options)
        return ctx

    @classmethod
    def _shared(cls, browser: "Browser") -> "BrowserContext":
        """The browser's own session as a context."""
        return cls(browser, browser._session_id, False, False, {})

    def _need_events(self, what: str) -> None:
        if not self._events_on:
            raise errors.usage(f"{what} needs an intercepting context (the default for new_context)")

    def _remember(self, page: "Page") -> None:
        """Keep a page the context did not open itself (a popup)."""
        with self._pages_lock:
            self._pages.append(page)

    @property
    def browser(self) -> "Browser":
        """The browser this context belongs to."""
        return self._browser

    def new_page(self) -> "Page":
        """A new page; `goto` loads a URL."""
        from ._page import Page

        page = Page(self)
        with self._pages_lock:
            self._pages.append(page)
        return page

    @property
    def pages(self) -> List["Page"]:
        """The pages open in this context, popups included."""
        with self._pages_lock:
            self._pages = [p for p in self._pages if not p.is_closed()]
            return list(self._pages)

    def set_default_timeout(self, timeout: float) -> None:
        """How long actions and waits of the context's later pages wait, in ms."""
        self._timeouts["action"] = timeout

    def set_default_navigation_timeout(self, timeout: float) -> None:
        self._timeouts["navigation"] = timeout

    def add_init_script(self, script: Optional[str] = None, path: Optional[str] = None) -> None:
        """A script every page of the context runs at the start of each document, before the page's own."""
        from ._page import _script_source

        source = _script_source(script, path)
        self._init_scripts.append(source)
        for p in self.pages:
            p._install_init_script(source)

    def expose_function(self, name: str, callback: Callable[..., Any]) -> None:
        """Make `name(...args)` in every page call `callback(*args)` here, as Playwright's `exposeFunction`."""
        self._expose(name, callback, False)

    def expose_binding(self, name: str, callback: Callable[..., Any], handle: Optional[bool] = None) -> None:
        """Like `expose_function`; `callback` gets a source dict (`page`, `context`, `frame`) first."""
        self._expose(name, callback, True)

    def _expose(self, name: str, callback: Callable[..., Any], with_source: bool) -> None:
        self._need_events("context.exposeFunction")
        events.add_binding(self._hub.state, name, callback, with_source)
        script = events.binding_script(name)
        self.add_init_script(script)
        for p in self.pages:
            if p._page_id is not None:
                try:
                    p.evaluate(f"({script}, 0)")
                except errors.Error:
                    pass

    def _resolve(self, url: str) -> str:
        from ._urls import resolve_against

        return resolve_against(self._base_url, url)

    def route(self, url: Any, handler: Callable[..., Any], times: Optional[int] = None) -> None:
        """Answer every request of the context's pages whose URL matches with `handler`."""
        self._need_events("context.route")
        events.add_route(self._hub.state, UrlMatcher(url, self._resolve), handler, times)
        self._hub.sync_routing(self._browser._wire, self._session_id)

    def unroute(self, url: Any, handler: Optional[Callable[..., Any]] = None) -> None:
        from ._page import _unroute

        _unroute(self._hub.state, url, handler, self._resolve)
        self._hub.sync_routing(self._browser._wire, self._session_id)

    def unroute_all(self, behavior: Optional[str] = None) -> None:
        """Remove every route of the context."""
        with self._hub.state.lock:
            self._hub.state.routes = []
        self._hub.sync_routing(self._browser._wire, self._session_id)

    def on(self, event: str, f: Callable[..., Any]) -> None:
        """Call `f` for every `event` of the context's pages: `page`,
        `request`, `response`, `requestfinished`, `requestfailed`."""
        self._hub.state.add_listener(event, f)

    def once(self, event: str, f: Callable[..., Any]) -> None:
        self._hub.state.add_listener(event, f, once=True)

    def remove_listener(self, event: str, f: Callable[..., Any]) -> None:
        self._hub.state.remove_listener(event, f)

    off = remove_listener

    def expect_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return events.EventContextManager(self._hub.state, event, predicate, self._timeouts["action"] if timeout is None else timeout, "browserContext.waitForEvent")

    def expect_page(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        """`with context.expect_page() as info: <action>`, then `info.value`: the next page opened in the context."""
        return self.expect_event("page", predicate, timeout)

    def wait_for_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> Any:
        with self.expect_event(event, predicate, timeout) as info:
            pass
        return info.value

    def close(self, reason: Optional[str] = None) -> None:
        """Close every page, and the context's session with its cookies and storage."""
        if self._closed:
            return
        self._closed = True
        with self._pages_lock:
            pages, self._pages = self._pages, []
        for p in pages:
            try:
                p.close()
            except errors.Error:
                pass
        if self._recording_har:
            self._recording_har = False
            self._har(Request("vs_net_har").arg("stop"))
        self._hub.state.close()
        if self._own:
            try:
                self._browser._wire.call(Request("vs_session_close").arg(self._session_id))
            except errors.Error:
                pass
            self._browser._forget(self)

    # --- cookies ------------------------------------------------------

    def _jar_page(self) -> str:
        """A page whose jar the cookie calls go through."""
        for p in self.pages:
            if p._page_id is not None:
                return p._page_id
        return self.new_page()._ensure_open()

    def _jar(self, op: str, rows: Optional[List[Dict[str, Any]]] = None) -> List[Dict[str, Any]]:
        import json

        req = Request("vs_cookies").arg(self._jar_page()).arg(op).flag("session", self._session_id)
        if rows is not None:
            req.arg(base64.b64encode(dumps(rows).encode("utf-8")).decode("ascii"))
        resp = self._browser._wire.call(req)
        try:
            got = json.loads(resp.body[0]) if resp.body else []
        except ValueError:
            got = []
        return [_from_wire(c) for c in got if isinstance(c, dict)] if isinstance(got, list) else []

    def add_cookies(self, cookies: Sequence[Dict[str, Any]]) -> None:
        """Add cookies to the context's jar: dicts with `name`, `value`, and
        `url` or `domain` and `path`; optional `expires` (Unix seconds),
        `httpOnly`, `secure` and `sameSite`."""
        self._jar("set", [_to_wire(c) for c in cookies])

    def cookies(self, urls: Union[str, Sequence[str], None] = None) -> List[Dict[str, Any]]:
        """The context's cookies, HttpOnly ones included; with `urls`, only
        those that go with a request to one of them."""
        all_ = self._jar("list")
        if not urls:
            return all_
        us = [urls] if isinstance(urls, str) else list(urls)
        return [c for c in all_ if any(_goes_with(c, u) for u in us)]

    def clear_cookies(self, name: Optional[str] = None, domain: Optional[str] = None, path: Optional[str] = None) -> None:
        """Remove the cookies the filter matches (all, without one)."""
        keep: List[Dict[str, Any]] = []
        if name is not None or domain is not None or path is not None:

            def hit(want: Optional[str], v: str) -> bool:
                return want is None or want == v

            keep = [c for c in self._jar("list") if not (hit(name, c["name"]) and hit(domain, c["domain"]) and hit(path, c["path"]))]
        self._jar("clear")
        if keep:
            rows = []
            for c in keep:
                row = {"name": c["name"], "value": c["value"], "domain": c["domain"], "path": c["path"]}
                if c["expires"] > 0:
                    row["expires_unix"] = c["expires"]
                row.update({"secure": c["secure"], "http_only": c["httpOnly"], "same_site": c["sameSite"]})
                rows.append(row)
            self._jar("set", rows)

    def storage_state(self, path: Optional[Union[str, "os.PathLike[str]"]] = None, indexed_db: Optional[bool] = None) -> Dict[str, Any]:
        """The context's cookies and the localStorage of its pages' origins;
        with `path`, also written there as JSON."""
        from ._storage import storage_state

        return storage_state(self, path)

    # --- emulation ----------------------------------------------------

    def set_offline(self, offline: bool) -> None:
        """Fail every request, and report `navigator.onLine` false, while `offline`."""
        emulate(self, {"offline": bool(offline)})

    def set_geolocation(self, geolocation: Optional[Dict[str, float]]) -> None:
        """The position `navigator.geolocation` reports; None makes it unavailable."""
        emulate(self, {"geolocation": None if geolocation is None else geolocation_json(geolocation)})

    def grant_permissions(self, permissions: Sequence[str], origin: Optional[str] = None) -> None:
        """Grant permissions (`geolocation`, `notifications`, ...), as `navigator.permissions` reports them."""
        for p in permissions:
            if p not in self._granted:
                self._granted.append(p)
        emulate(self, {"permissions": list(self._granted)})

    def clear_permissions(self) -> None:
        self._granted = []
        emulate(self, {"permissions": []})

    def set_extra_http_headers(self, headers: Dict[str, str]) -> None:
        """Headers every request of the context carries."""
        emulate(self, {"extraHTTPHeaders": {k.lower(): str(v) for k, v in headers.items()}})

    def set_http_credentials(self, http_credentials: Optional[Dict[str, Any]]) -> None:
        """Credentials for HTTP authentication; None stops sending them."""
        emulate(self, {"httpCredentials": None if http_credentials is None else credentials_json(http_credentials)})

    # --- HAR ----------------------------------------------------------

    def _har(self, req: Request) -> None:
        self._browser._wire.call(req.flag("session", self._session_id))

    def _start_har(self, options: Dict[str, Any]) -> None:
        req = Request("vs_net_har").arg("record").arg(os.path.abspath(os.fspath(options["record_har_path"])))
        if options.get("record_har_url_filter") is not None:
            f = options["record_har_url_filter"]
            req.flag("url-filter", f if isinstance(f, str) else f.pattern)
        if options.get("record_har_content") is not None:
            req.flag("content", options["record_har_content"])
        self._har(req)
        self._recording_har = True

    def route_from_har(self, har: Union[str, "os.PathLike[str]"], url: Optional[str] = None, not_found: Optional[str] = None, update: Optional[bool] = None, **_: Any) -> None:
        """Answer the context's requests from a HAR file, before any route.
        `not_found="fallback"` lets requests the HAR lacks through; the default aborts them."""
        req = Request("vs_net_har").arg("replay").arg(os.path.abspath(os.fspath(har)))
        if url is not None:
            req.flag("url", url if isinstance(url, str) else url.pattern)
        if not_found == "fallback":
            req.flag("not-found", "fallback")
        self._har(req)

    # --- the rest -----------------------------------------------------

    @property
    def request(self) -> Any:
        """API requests that share this context's cookies."""
        from ._api import APIRequestContext

        return APIRequestContext(self._browser, self, None, self._base_url)

    @property
    def clock(self) -> Any:
        """Fake time for every page of the context."""
        from ._clock import Clock

        return Clock(context=self)

    @property
    def tracing(self) -> Any:
        """Trace the context's actions, screenshots and network."""
        from ._tracing import Tracing

        return Tracing(self)
