"""WebSockets, workers and file choosers, from what the page shims report
on the session stream (vibesurfer's `engine/shims`): `ws*` rows for
sockets (and routed sockets the client answers), `worker` /
`workerClose`, and `filechooser`. Calls back into the page go through
`window.__ts`. Socket handlers run in order on one thread per page."""

from __future__ import annotations

import base64
import queue
import threading
import time
from typing import TYPE_CHECKING, Any, Callable, Dict, List, Optional, Tuple, Union

from . import _errors as errors
from ._net import UrlMatcher

if TYPE_CHECKING:
    from ._page import Page

Payload = Union[str, bytes]


def _from_wire(d: Any) -> Payload:
    if not isinstance(d, dict):
        return ""
    if isinstance(d.get("b"), str):
        try:
            return base64.b64decode(d["b"])
        except ValueError:
            return b""
    s = d.get("s")
    return s if isinstance(s, str) else ""


def _to_wire(m: Payload) -> Dict[str, str]:
    if isinstance(m, (bytes, bytearray)):
        return {"b": base64.b64encode(bytes(m)).decode("ascii")}
    return {"s": str(m)}


class _Serial:
    """Runs tasks one after another on a thread of its own."""

    def __init__(self) -> None:
        self._q: "queue.Queue[Callable[[], Any]]" = queue.Queue()
        self._thread: Optional[threading.Thread] = None
        self._lock = threading.Lock()

    def submit(self, fn: Callable[[], Any]) -> None:
        with self._lock:
            if self._thread is None:
                self._thread = threading.Thread(target=self._run, name="testsurfer-sockets", daemon=True)
                self._thread.start()
        self._q.put(fn)

    def _run(self) -> None:
        while True:
            fn = self._q.get()
            try:
                fn()
            except Exception:  # noqa: BLE001 - a handler's error does not stop the others
                pass


class WebSocket:
    """A WebSocket the page opened (Playwright's `page.on("websocket")`).
    Events: `framesent` and `framereceived` (with the payload, a str or
    bytes), `socketerror`, `close`."""

    def __init__(self, url: str) -> None:
        self._url = url
        self._history: List[Tuple[str, Any]] = []
        self._cond = threading.Condition()
        self._closed = False
        self._listeners: List[Tuple[str, Callable[..., Any], bool]] = []

    def __repr__(self) -> str:
        return f"<WebSocket url={self._url!r}>"

    def _push(self, name: str, payload: Any = None) -> None:
        with self._cond:
            if name == "close":
                if self._closed:
                    return
                self._closed = True
            self._history.append((name, payload))
            self._cond.notify_all()
            listeners = [(h, once) for (n, h, once) in self._listeners if n == name]
            self._listeners = [x for x in self._listeners if not (x[0] == name and x[2])]
        for h, _ in listeners:
            try:
                h(self if name == "close" else payload)
            except Exception:  # noqa: BLE001
                pass

    @property
    def url(self) -> str:
        return self._url

    def is_closed(self) -> bool:
        return self._closed

    def on(self, event: str, handler: Callable[..., Any]) -> None:
        with self._cond:
            self._listeners.append((event, handler, False))

    def once(self, event: str, handler: Callable[..., Any]) -> None:
        with self._cond:
            self._listeners.append((event, handler, True))

    def remove_listener(self, event: str, handler: Callable[..., Any]) -> None:
        with self._cond:
            self._listeners = [x for x in self._listeners if not (x[0] == event and x[1] == handler)]

    def wait_for_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> Any:
        """The first `event` (that `predicate` accepts), from the socket's
        start: events nobody waited for are kept, so none is missed."""
        budget = 30000.0 if timeout is None else timeout
        deadline = time.monotonic() + budget / 1000.0
        with self._cond:
            while True:
                for name, payload in self._history:
                    if name == event and (predicate is None or predicate(payload)):
                        return payload
                left = deadline - time.monotonic()
                if left <= 0:
                    raise errors.TimeoutError(f"webSocket.waitForEvent: Timeout {int(budget)}ms exceeded")
                self._cond.wait(left)

    def expect_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "_WsExpect":
        return _WsExpect(self, event, predicate, timeout)

    def wait_for_frame_sent(self, timeout: Optional[float] = None) -> Payload:
        """The first frame the page sent."""
        return self.wait_for_event("framesent", timeout=timeout)

    def wait_for_frame_received(self, timeout: Optional[float] = None) -> Payload:
        """The first frame the page received."""
        return self.wait_for_event("framereceived", timeout=timeout)


class _WsExpect:
    def __init__(self, ws: WebSocket, event: str, predicate: Any, timeout: Optional[float]) -> None:
        self._args = (ws, event, predicate, timeout)
        self._value: Any = None
        self._done = False

    def __enter__(self) -> "_WsExpect":
        return self

    @property
    def value(self) -> Any:
        if not self._done:
            ws, event, predicate, timeout = self._args
            self._value = ws.wait_for_event(event, predicate, timeout)
            self._done = True
        return self._value

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        if exc_type is None:
            _ = self.value


class WebSocketRoute:
    """A socket the page opened that a `route_web_socket` handler answers.
    The page side talks to the page; `connect_to_server` gives the side
    that talks to the real server."""

    def __init__(self, page: "Page", id: int, url: str, server_side: bool) -> None:
        self._page = page
        self._id = id
        self._url = url
        self._server_side = server_side
        self._on_message: Optional[Callable[[Payload], Any]] = None
        self._on_close: Optional[Callable[..., Any]] = None
        self._server: Optional[WebSocketRoute] = None
        self._lock = threading.Lock()

    @property
    def url(self) -> str:
        return self._url

    def send(self, message: Payload) -> None:
        """Send to the page (page side) or to the server (server side)."""
        if not self._server_side:
            ws = _socket(self._page, self._id)
            if ws is not None:
                ws._push("framereceived", message)
        f = "wsServerSend" if self._server_side else "wsDeliver"
        _ws_call(self._page, f, [self._id, _to_wire(message)])

    def close(self, code: Optional[int] = None, reason: Optional[str] = None) -> None:
        """Close the page's socket (page side) or the server's (server side)."""
        f = "wsServerClose" if self._server_side else "wsCloseFake"
        _ws_call(self._page, f, [self._id, 1000 if code is None else code, reason or ""])

    def on_message(self, handler: Callable[[Payload], Any]) -> None:
        """Handle each message instead of passing it on."""
        self._on_message = handler

    def on_close(self, handler: Callable[..., Any]) -> None:
        """Handle the close instead of passing it on: `handler(code, reason)`."""
        self._on_close = handler

    def connect_to_server(self) -> "WebSocketRoute":
        """Connect to the real server; messages flow through unless a handler takes them."""
        if self._server_side:
            raise errors.usage("connectToServer must be called on the page side")
        with self._lock:
            if self._server is not None:
                return self._server
            s = WebSocketRoute(self._page, self._id, self._url, True)
            self._server = s
        _serial(self._page).submit(lambda: _ws_call(self._page, "wsConnect", [self._id]))
        return s

    def _page_message(self, m: Payload) -> None:
        if self._on_message is not None:
            self._on_message(m)
        elif self._server is not None:
            self._server.send(m)

    def _server_message(self, m: Payload) -> None:
        h = self._server._on_message if self._server is not None else None
        if h is not None:
            h(m)
        else:
            self.send(m)

    def _page_closed(self, code: Optional[int], reason: Optional[str]) -> None:
        if self._on_close is not None:
            self._on_close(code, reason)
        elif self._server is not None:
            self._server.close(code, reason)
        _ws_call(self._page, "wsCloseFake", [self._id, 1000 if code is None else code, reason or ""])

    def _server_closed(self, code: Optional[int], reason: Optional[str]) -> None:
        h = self._server._on_close if self._server is not None else None
        if h is not None:
            h(code, reason)
        else:
            self.close(code, reason)


class Worker:
    """A dedicated worker the page started."""

    def __init__(self, page: "Page", id: int, url: str) -> None:
        self._page = page
        self._id = id
        self._url = url

    def __repr__(self) -> str:
        return f"<Worker url={self._url!r}>"

    def __eq__(self, other: object) -> bool:
        return isinstance(other, Worker) and other._id == self._id and other._page is self._page

    def __hash__(self) -> int:
        return hash((id(self._page), self._id))

    @property
    def url(self) -> str:
        return self._url

    def evaluate(self, expression: str, arg: Any = None) -> Any:
        """Run `expression` (a function, or an expression) in the worker and return its result."""
        src = expression if _is_function(expression) else f"() => ({expression})"
        return self._page.evaluate("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", [self._id, src, arg])


def _is_function(src: str) -> bool:
    """Whether `src` is a function (`function ...`, `(a) => ...`, `a => ...`,
    any of them `async`), not an expression."""
    s = src.lstrip()
    if s.startswith("async"):
        s = s[5:].lstrip()
    if s.startswith("(") or s.startswith("function"):
        return True
    i = 0
    while i < len(s) and (s[i].isalnum() or s[i] in "_$"):
        i += 1
    return i > 0 and s[i:].lstrip().startswith("=>")


class FileChooser:
    """A file input the page tried to open (Playwright's `filechooser`)."""

    def __init__(self, page: "Page", id: int, multiple: bool) -> None:
        self._page = page
        self._id = id
        self._multiple = multiple

    def __repr__(self) -> str:
        return f"<FileChooser multiple={self._multiple}>"

    @property
    def page(self) -> "Page":
        return self._page

    def is_multiple(self) -> bool:
        return self._multiple

    def set_files(self, files: Any, timeout: Optional[float] = None, no_wait_after: Optional[bool] = None) -> None:
        """Put `files` in the input, as a user picking them would: paths, or
        `{"name", "mimeType", "buffer"}` dicts."""
        from ._locator import _files_payload

        items = [
            {"name": f["name"], "type": f["mimeType"] if f["path"] is None else "", "b64": base64.b64encode(f["bytes"]).decode("ascii")}
            for f in _files_payload(files, "fileChooser.setFiles")
        ]
        self._page.evaluate(
            """([id, files]) => {
              const input = window.__ts.fcEls[id];
              const dt = new DataTransfer();
              for (const f of files) {
                const bin = atob(f.b64), u = new Uint8Array(bin.length);
                for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
                dt.items.add(new File([u], f.name, { type: f.type }));
              }
              input.files = dt.files;
              input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
              input.dispatchEvent(new Event('change', { bubbles: true }));
              return null;
            }""",
            [self._id, items],
        )


def _serial(page: "Page") -> _Serial:
    with page._hooks_lock:
        s = page._hooks.get("serial")
        if s is None:
            s = _Serial()
            page._hooks["serial"] = s
        return s


def _socket(page: "Page", wid: int) -> Optional[WebSocket]:
    with page._hooks_lock:
        return page._hooks["sockets"].get(wid)


def _routed(page: "Page", wid: int) -> Optional[WebSocketRoute]:
    with page._hooks_lock:
        return page._hooks["routed"].get(wid)


def _ws_call(page: "Page", f: str, args: List[Any]) -> None:
    page.evaluate(f"(a) => {{ if (window.__ts && window.__ts.{f}) window.__ts.{f}(...a); return null; }}", args)


def route_web_socket(page: "Page", url: Any, handler: Callable[[WebSocketRoute], Any]) -> None:
    matcher = UrlMatcher(url, lambda s: page._resolve_url(s).replace("http", "ws", 1))
    with page._hooks_lock:
        page._hooks["routes"].insert(0, (matcher, handler))
    on = "window.__ts && (window.__ts.wsRouting = true);"
    page.add_init_script(on)
    if page._page_id is not None:
        page.evaluate(f"() => {{ {on} return null; }}")


def hook_event(page: "Page", e: Dict[str, Any]) -> bool:
    """A shim row for sockets, workers or file choosers. Returns False for other rows."""
    t = e.get("t") or ""
    wid = e.get("id") if isinstance(e.get("id"), int) else 0
    if t.startswith("ws"):
        return _socket_event(page, t, wid, e)
    s = page._events
    if t == "worker":
        w = Worker(page, wid, e.get("url") or "")
        with page._hooks_lock:
            page._hooks["workers"][wid] = w
        s.deliver("worker", w)
    elif t == "workerClose":
        with page._hooks_lock:
            page._hooks["workers"].pop(wid, None)
    elif t == "filechooser":
        s.deliver("filechooser", FileChooser(page, wid, bool(e.get("multiple"))))
    else:
        return False
    return True


def _socket_event(page: "Page", t: str, wid: int, e: Dict[str, Any]) -> bool:
    """A WebSocket shim row (type `t`, socket `wid`). Returns False for an unknown type."""
    code = e.get("code") if isinstance(e.get("code"), int) else None
    reason = e.get("reason") if isinstance(e.get("reason"), str) else None
    if t == "ws":
        ws = WebSocket(e.get("url") or "")
        with page._hooks_lock:
            page._hooks["sockets"][wid] = ws
        page._events.deliver("websocket", ws)
    elif t in ("wsSent", "wsRecv"):
        ws = _socket(page, wid)
        if ws is not None:
            ws._push("framesent" if t == "wsSent" else "framereceived", _from_wire(e.get("d")))
    elif t in ("wsClose", "wsError"):
        ws = _socket(page, wid)
        if ws is not None:
            if t == "wsError":
                ws._push("socketerror", "error")
            ws._push("close")
    elif t == "wsRouted":
        _routed_socket(page, wid, e.get("url") or "")
    elif t == "wsPageSend":
        m = _from_wire(e.get("d"))
        ws = _socket(page, wid)
        if ws is not None:
            ws._push("framesent", m)
        r = _routed(page, wid)
        if r is not None:
            _serial(page).submit(lambda: r._page_message(m))
    elif t == "wsPageClose":
        r = _routed(page, wid)
        if r is not None:
            _serial(page).submit(lambda: r._page_closed(code, reason))
        ws = _socket(page, wid)
        if ws is not None:
            ws._push("close")
    elif t == "wsServerMsg":
        r = _routed(page, wid)
        if r is not None:
            m = _from_wire(e.get("d"))
            _serial(page).submit(lambda: r._server_message(m))
    elif t == "wsServerClose":
        r = _routed(page, wid)
        if r is not None:
            _serial(page).submit(lambda: r._server_closed(code, reason))
    elif t in ("wsServerOpen", "wsServerError"):
        pass
    else:
        return False
    return True


def _routed_socket(page: "Page", wid: int, url: str) -> None:
    """A socket the page opened while routing is on: kept, delivered, then
    handed to the first route matching `url`, or connected to the server."""
    route = WebSocketRoute(page, wid, url, False)
    ws = WebSocket(url)
    with page._hooks_lock:
        page._hooks["sockets"][wid] = ws
        page._hooks["routed"][wid] = route
        handler = next((h for m, h in page._hooks["routes"] if m.matches(url)), None)
    page._events.deliver("websocket", ws)

    def run() -> None:
        try:
            _ws_call(page, "wsOpen", [wid])
        except errors.Error:
            pass
        if handler is not None:
            handler(route)
        else:
            route.connect_to_server()

    _serial(page).submit(run)

