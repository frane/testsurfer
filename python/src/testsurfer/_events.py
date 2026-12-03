"""Events: what a context's pages report, read from one stream.

vibesurfer puts everything on the session's `vs_net_poll` stream:
network traffic, popups, closes and dialogs, and the page events its
shims record (console, page errors, the document lifecycle, binding
calls). A context reads it in one background thread and hands each
event to its page's listeners, waiters, logs, routes and bindings.
Handlers that may call back into the page (routes, dialogs, bindings,
socket routes) run on threads of their own.
"""

from __future__ import annotations

import inspect
import itertools
import threading
import time
import weakref
from typing import TYPE_CHECKING, Any, Callable, Dict, List, Optional, Tuple

from . import _errors as errors
from ._net import Overrides, Request, Response, Route, UrlMatcher, parse_stream, unb64
from ._serialize import dumps
from ._wire import Request as WireRequest
from ._wire import Wire

if TYPE_CHECKING:
    from ._context import BrowserContext
    from ._page import Page

# How long a stream read blocks in the daemon when nothing happens.
POLL_WAIT_MS = 1000
# Kept per page, as Playwright keeps them.
CONSOLE_CAP = 200
REQUEST_CAP = 100

_ids = itertools.count(1)
_sw_ids = itertools.count(1 << 62)


def spawn(fn: Callable[..., Any], *args: Any) -> None:
    """Run `fn(*args)` on a thread of its own; its errors are dropped,
    as a handler's errors are in an event-driven client."""

    def run() -> None:
        try:
            fn(*args)
        except Exception:  # noqa: BLE001
            pass

    threading.Thread(target=run, daemon=True).start()


class ConsoleMessage:
    """A console message from the page."""

    def __init__(self, type: str, text: str, args: List[Any], worker: Any, page: Any) -> None:
        self._type = type
        self._text = text
        self._args = args
        self._worker = worker
        self._page = page

    def __repr__(self) -> str:
        return f"<ConsoleMessage {self._type} {self._text!r}>"

    @property
    def type(self) -> str:
        """`log`, `info`, `warning`, `error` or `debug`."""
        return self._type

    @property
    def text(self) -> str:
        return self._text

    @property
    def args(self) -> List[Any]:
        """The arguments as JSON values (None for what JSON cannot hold)."""
        return list(self._args)

    @property
    def worker(self) -> Any:
        """The worker that logged it, when a worker did."""
        return self._worker

    @property
    def page(self) -> Any:
        return self._page


class PageError:
    """An uncaught error in the page."""

    def __init__(self, name: str, message: str, stack: str) -> None:
        self.name = name
        self.message = message
        self.stack = stack

    def __repr__(self) -> str:
        return f"<PageError {self.name}: {self.message}>"

    def __str__(self) -> str:
        return self.message if self.name in ("", "Error") else f"{self.name}: {self.message}"


class Dialog:
    """An `alert`, `confirm` or `prompt` the page opened. Answer it, or it is dismissed."""

    def __init__(self, id: int, type: str, message: str, default_value: str, wire: Wire, session_id: str, page: Any) -> None:
        self._id = id
        self._type = type
        self._message = message
        self._default_value = default_value
        self._wire = wire
        self._session_id = session_id
        self._answered = False
        self._lock = threading.Lock()
        self._page = page

    def __repr__(self) -> str:
        return f"<Dialog {self._type} {self._message!r}>"

    @property
    def type(self) -> str:
        """`alert`, `confirm`, `prompt` or `beforeunload`."""
        return self._type

    @property
    def message(self) -> str:
        return self._message

    @property
    def default_value(self) -> str:
        """A prompt's default text."""
        return self._default_value

    @property
    def page(self) -> Any:
        return self._page

    def _answer(self, accept: bool, text: Optional[str]) -> None:
        with self._lock:
            if self._answered:
                raise errors.usage("Cannot accept dialog which is already handled!")
            self._answered = True
        req = WireRequest("vs_net_dialog").arg(self._id).arg("accept" if accept else "dismiss").flag("session", self._session_id)
        if text is not None:
            req.flag("text", text)
        self._wire.call(req)

    def accept(self, prompt_text: Optional[str] = None) -> None:
        """Accept (OK); a prompt gets `prompt_text`, or its default."""
        self._answer(True, prompt_text)

    def dismiss(self) -> None:
        """Dismiss (Cancel)."""
        self._answer(False, None)


class _Waiter:
    __slots__ = ("test", "done", "value", "cancelled")

    def __init__(self, test: Callable[[str, Any], bool]) -> None:
        self.test = test
        self.done = threading.Event()
        self.value: Any = None
        self.cancelled = False


class EventState:
    """One page's (or the context's) listeners, waiters, logs and handlers."""

    def __init__(self) -> None:
        self.lock = threading.RLock()
        self.listeners: List[Tuple[str, Callable[..., Any], bool]] = []
        self.waiters: List[_Waiter] = []
        self.dialogs: List[Tuple[Callable[..., Any], bool]] = []
        self.bindings: Dict[str, Tuple[Callable[..., Any], bool]] = {}
        self.routes: List[Dict[str, Any]] = []
        self.console: List[ConsoleMessage] = []
        self.errors: List[PageError] = []
        self.requests: List[Request] = []
        # `set_extra_http_headers`, lowercase names.
        self.extra_headers: Dict[str, str] = {}
        self.closed = False

    def deliver(self, name: str, payload: Any) -> None:
        """Hand an event to waiters (once) and listeners."""
        with self.lock:
            keep = []
            for w in self.waiters:
                if w.cancelled:
                    continue
                ok = False
                try:
                    ok = w.test(name, payload)
                except Exception:  # noqa: BLE001 - a predicate that fails does not match
                    ok = False
                if ok:
                    w.value = (name, payload)
                    w.done.set()
                else:
                    keep.append(w)
            self.waiters = keep
            listeners = [(i, h, once) for i, (n, h, once) in enumerate(self.listeners) if n == name]
            if any(once for _, _, once in listeners):
                drop = {i for i, _, once in listeners if once}
                self.listeners = [x for i, x in enumerate(self.listeners) if i not in drop]
        for _, h, _ in listeners:
            try:
                h(payload)
            except Exception:  # noqa: BLE001 - a listener's error does not stop the stream
                pass

    def close(self) -> None:
        """Fail every waiter: the page or context closed."""
        with self.lock:
            self.closed = True
            waiters, self.waiters = self.waiters, []
        for w in waiters:
            w.cancelled = True
            w.done.set()

    def add_listener(self, name: str, handler: Callable[..., Any], once: bool = False) -> None:
        with self.lock:
            self.listeners.append((name, handler, once))

    def remove_listener(self, name: str, handler: Callable[..., Any]) -> None:
        with self.lock:
            self.listeners = [x for x in self.listeners if not (x[0] == name and x[1] == handler)]
            if name == "dialog":
                self.dialogs = [d for d in self.dialogs if d[0] != handler]

    def waiter(self, test: Callable[[str, Any], bool]) -> _Waiter:
        w = _Waiter(test)
        with self.lock:
            if self.closed:
                w.cancelled = True
                w.done.set()
            else:
                self.waiters.append(w)
        return w

    def drop_waiter(self, w: _Waiter) -> None:
        with self.lock:
            w.cancelled = True
            self.waiters = [x for x in self.waiters if x is not w]


def wait(state: EventState, w: _Waiter, timeout_ms: float, what: str) -> Tuple[str, Any]:
    """Wait for a waiter, failing after `timeout_ms` (zero: no limit)."""
    got = w.done.wait(None if timeout_ms <= 0 else timeout_ms / 1000.0)
    if not got:
        state.drop_waiter(w)
        raise errors.TimeoutError(f"{what}: Timeout {int(timeout_ms)}ms exceeded while waiting for event")
    if w.cancelled or w.value is None:
        raise errors.usage(f"{what}: Target page, context or browser has been closed")
    return w.value


class EventInfo:
    """What an `expect_*` block waited for: `.value`, once the block ends."""

    def __init__(self, cm: "EventContextManager") -> None:
        self._cm = cm

    @property
    def value(self) -> Any:
        return self._cm._result()

    def is_done(self) -> bool:
        return self._cm._done


class EventContextManager:
    """Registers a waiter on entry, so an event the block's action causes
    is not missed; waits for it on exit."""

    def __init__(self, state: EventState, event: str, predicate: Optional[Callable[[Any], bool]], timeout: float, what: str) -> None:
        self._state = state
        self._event = event
        self._predicate = predicate
        self._timeout = timeout
        self._what = what
        self._value: Any = None
        self._error: Optional[BaseException] = None
        self._done = False
        self._waiter: Any = None

    def _test(self, name: str, payload: Any) -> bool:
        return name == self._event and (self._predicate is None or bool(self._predicate(payload)))

    def __enter__(self) -> EventInfo:
        self._waiter = self._state.waiter(self._test)
        return EventInfo(self)

    def _result(self) -> Any:
        if not self._done:
            try:
                _, self._value = wait(self._state, self._waiter, self._timeout, self._what)
            except errors.Error as e:
                self._error = e
            self._done = True
        if self._error is not None:
            raise self._error
        return self._value

    def __exit__(self, exc_type: Any, exc: Any, tb: Any) -> None:
        if exc_type is not None:
            self._state.drop_waiter(self._waiter)
            return
        self._result()


class Hub:
    """The context side: its pages by id, the requests in flight, routing."""

    def __init__(self) -> None:
        self.lock = threading.RLock()
        self.pages: Dict[str, "weakref.ref[Page]"] = {}
        # Popups, which get their own navigation request only.
        self.popups: List[str] = []
        # The popup whose navigation request comes next.
        self.pending_popup: Optional[str] = None
        self.requests: Dict[int, Tuple[Request, List[str]]] = {}
        self.routing = False
        self.routing_lock = threading.Lock()
        self.state = EventState()
        # Where a redirect leads, to the request that redirected.
        self.redirects: Dict[str, Request] = {}
        # Each page's last main-document response (what `goto` returns).
        self.last_nav: Dict[str, Response] = {}

    def register(self, page_id: str, page: "Page") -> None:
        with self.lock:
            self.pages[page_id] = weakref.ref(page)

    def page(self, page_id: str) -> Optional["Page"]:
        with self.lock:
            ref = self.pages.get(page_id)
        return ref() if ref is not None else None

    def net_pages(self) -> List[Tuple[str, "Page"]]:
        """Pages that get session-wide network events: every non-popup page."""
        with self.lock:
            items = [(k, r()) for k, r in self.pages.items() if k not in self.popups]
        return [(k, p) for k, p in items if p is not None]

    def _live_pages(self) -> List["Page"]:
        with self.lock:
            refs = list(self.pages.values())
        return [p for p in (r() for r in refs) if p is not None]

    def any_routes(self) -> bool:
        if any(p._events.routes for p in self._live_pages()):
            return True
        return bool(self.state.routes)

    def extra_headers(self, pages: List["Page"]) -> Dict[str, str]:
        """The context's extra headers, then the pages'."""
        out = dict(self.state.extra_headers)
        for p in pages:
            out.update(p._events.extra_headers)
        return out

    def any_extra_headers(self) -> bool:
        return bool(self.state.extra_headers) or any(p._events.extra_headers for p in self._live_pages())

    def sync_routing(self, wire: Wire, session_id: str) -> None:
        """Hold requests while any route or extra header exists."""
        with self.routing_lock:
            want = self.any_routes() or self.any_extra_headers()
            if self.routing != want:
                self.routing = want
                wire.call(WireRequest("vs_net_route").arg("on" if want else "off").flag("session", session_id))


def start(ctx: "BrowserContext") -> None:
    """Start reading the context's stream."""
    ref = weakref.ref(ctx)
    wire = ctx._browser._wire
    session = ctx._session_id

    def run() -> None:
        while True:
            c = ref()
            if c is None or c._closed:
                return
            del c
            try:
                resp = wire.call(WireRequest("vs_net_poll").flag("session", session).flag("wait-ms", POLL_WAIT_MS))
            except errors.Error:
                time.sleep(0.1)
                continue
            c = ref()
            if c is None:
                return
            for kind, ev in parse_stream(resp.body):
                try:
                    _dispatch(c, kind, ev)
                except Exception:  # noqa: BLE001 - one bad event does not stop the stream
                    pass
            del c

    threading.Thread(target=run, name=f"testsurfer-events-{session}", daemon=True).start()


def _dispatch(ctx: "BrowserContext", kind: str, ev: Dict[str, Any]) -> None:
    from ._download import Download

    hub = ctx._hub
    if kind == "ev":
        p = hub.page(ev["page"])
        if p is not None:
            for e in ev["events"]:
                if isinstance(e, dict):
                    _page_event(p, e)
    elif kind == "req":
        wire = ctx._browser._wire
        popup = None
        if ev["nav"] and ev["main_frame"]:
            with hub.lock:
                popup, hub.pending_popup = hub.pending_popup, None
        owner = hub.page(popup) if popup is not None else None
        owners = [(popup, owner)] if owner is not None else hub.net_pages()
        # Extra headers are part of the request, as handlers and listeners see it.
        extra = hub.extra_headers([p for _, p in owners])
        headers = dict(ev["headers"])
        headers.update(extra)
        # A hop of a redirect already reported: linked, and let through without routes.
        with hub.lock:
            frm = hub.redirects.pop(ev["url"], None)
        request = Request(ev["id"], ev["url"], ev["method"], headers, ev["body"], ev["kind"], ev["nav"], ev["main_frame"], wire, ctx._session_id)
        request._redirected_from = frm
        _on_request(ctx, request, frm, owners, bool(extra))
    elif kind == "res":
        _on_response(hub, ev)
    elif kind == "fin":
        with hub.lock:
            got = hub.requests.pop(ev["id"], None)
        if got is not None:
            _deliver_to(hub, got[1], "requestfinished", got[0])
    elif kind == "fail":
        with hub.lock:
            got = hub.requests.pop(ev["id"], None)
        if got is not None:
            if got[0]._failure is None:
                got[0]._failure = ev["error"]
            _deliver_to(hub, got[1], "requestfailed", got[0])
    elif kind == "page":
        _on_popup(ctx, ev["opener"], ev["page"], ev["url"])
    elif kind == "close":
        p = hub.page(ev["page"])
        if p is not None:
            p._mark_closed()
            p._events.deliver("close", p)
            # Waits still pending on the page fail now.
            p._events.close()
    elif kind == "crash":
        p = hub.page(ev["page"])
        if p is not None:
            p._events.deliver("crash", p)
    elif kind == "dialog":
        p = hub.page(ev["page"])
        if p is not None:
            d = Dialog(ev["id"], ev["kind"], ev["message"], ev["default"], ctx._browser._wire, ctx._session_id, p)
            _on_dialog(p, d)
    elif kind == "download":
        p = hub.page(ev["page"])
        if p is not None:
            d = Download(p, ev["id"], ev["filename"], ev["size"], ev["mime"], ev["url"], ev["error"])
            p._events.deliver("download", d)
    elif kind == "sw":
        _service_worker_response(ctx, ev["info"])


def _on_request(ctx: "BrowserContext", request: Request, frm: Optional[Request], owners: List[Tuple[str, "Page"]], extended: bool) -> None:
    """A new request: linked to the redirect it continues, kept, delivered
    to its pages and the context, then routed when routing is on."""
    hub = ctx._hub
    if frm is not None:
        frm._redirected_to = request
    with hub.lock:
        hub.requests[request._id] = (request, [k for k, _ in owners])
    for _, p in owners:
        s = p._events
        with s.lock:
            s.requests.append(request)
            if len(s.requests) > REQUEST_CAP:
                s.requests.pop(0)
        s.deliver("request", request)
    hub.state.deliver("request", request)
    if hub.routing:
        pages = [] if frm is not None else [p for _, p in owners]
        spawn(_route, ctx, request, pages, frm is not None, extended)


def _on_response(hub: Hub, ev: Dict[str, Any]) -> None:
    """A response to a known request: attached to it, noted as a redirect
    or a page's last navigation, and delivered."""
    from ._urls import resolve_against

    with hub.lock:
        got = hub.requests.get(ev["id"])
    if got is None:
        return
    request, owners = got
    response = Response(ev["id"], ev["url"], ev["status"], ev["reason"], ev["headers"], request)
    request._response = response
    if 300 <= ev["status"] < 400:
        loc = response.header_value("location")
        if loc is not None:
            nxt = resolve_against(response.url, loc)
            with hub.lock:
                hub.redirects[nxt] = request
    elif request.is_navigation_request() and request._main_frame:
        with hub.lock:
            for o in owners:
                hub.last_nav[o] = response
    _deliver_to(hub, owners, "response", response)


def _on_popup(ctx: "BrowserContext", opener: str, page_id: str, url: str) -> None:
    """A page the daemon opened as a popup: adopted, linked to its opener,
    and delivered to the opener and the context."""
    from ._page import Page

    hub = ctx._hub
    popup = Page._adopt(ctx, page_id, url)
    with hub.lock:
        hub.popups.append(page_id)
        hub.pending_popup = page_id
    ctx._remember(popup)
    o = hub.page(opener)
    if o is not None:
        popup._opener = weakref.ref(o)
        o._events.deliver("popup", popup)
    hub.state.deliver("page", popup)


def _call_handler(h: Callable[..., Any], *args: Any) -> Any:
    """Call `h` with as many of `args` as it takes."""
    try:
        sig = inspect.signature(h)
        params = list(sig.parameters.values())
        if any(p.kind == p.VAR_POSITIONAL for p in params):
            return h(*args)
        n = sum(1 for p in params if p.kind in (p.POSITIONAL_ONLY, p.POSITIONAL_OR_KEYWORD))
        return h(*args[: max(1, n)])
    except (TypeError, ValueError):
        return h(*args)


def _on_dialog(p: "Page", dialog: Dialog) -> None:
    """A dialog on `p`: answered by the page's first dialog handler, or
    dismissed when it has none."""
    s = p._events
    with s.lock:
        handler = None
        if s.dialogs:
            handler, once = s.dialogs[0]
            if once:
                s.dialogs.pop(0)

    def run() -> None:
        if handler is not None:
            handler(dialog)
        else:
            # No handler: dismissed, as Playwright does.
            dialog.dismiss()

    spawn(run)


def _service_worker_response(ctx: "BrowserContext", info: Dict[str, Any]) -> None:
    """A response a service worker built: a request and its response, body
    included, for every non-popup page (the page never asked the network for it)."""

    def text(k: str) -> str:
        v = info.get(k)
        return v if isinstance(v, str) else ""

    def headers(k: str) -> Dict[str, str]:
        out: Dict[str, str] = {}
        for pair in info.get(k) or []:
            if isinstance(pair, list) and len(pair) >= 2 and isinstance(pair[0], str) and isinstance(pair[1], str):
                out[pair[0].lower()] = pair[1]
        return out

    hub = ctx._hub
    rid = next(_sw_ids)
    request = Request(rid, text("url"), text("method"), headers("headers"), None, "fetch", False, True, ctx._browser._wire, ctx._session_id)
    status = info.get("status")
    response = Response(
        rid,
        text("url"),
        status if isinstance(status, int) else 200,
        text("statusText"),
        headers("responseHeaders"),
        request,
        unb64(text("body")),
        from_service_worker=True,
    )
    request._response = response
    owners = [k for k, _ in hub.net_pages()]
    _deliver_to(hub, owners, "request", request)
    _deliver_to(hub, owners, "response", response)
    _deliver_to(hub, owners, "requestfinished", request)


def _deliver_to(hub: Hub, owners: List[str], name: str, payload: Any) -> None:
    for pid in owners:
        p = hub.page(pid)
        if p is not None:
            p._events.deliver(name, payload)
    hub.state.deliver(name, payload)


def _page_event(page: "Page", e: Dict[str, Any]) -> None:
    """A page event the shims recorded."""
    from ._frame import Frame
    from ._hooks import hook_event

    if hook_event(page, e):
        return
    s = page._events
    t = e.get("t") or ""
    if t == "console":
        args = [a.get("v") if isinstance(a, dict) else None for a in (e.get("args") or [])]
        wid = e.get("worker")
        worker = page._worker(wid) if isinstance(wid, int) else None
        m = ConsoleMessage(e.get("type") or "log", e.get("text") or "", args, worker, page)
        with s.lock:
            s.console.append(m)
            if len(s.console) > CONSOLE_CAP:
                s.console.pop(0)
        s.deliver("console", m)
    elif t == "pageerror":
        err = PageError(e.get("name") or "Error", e.get("message") or "", e.get("stack") or "")
        with s.lock:
            s.errors.append(err)
            if len(s.errors) > CONSOLE_CAP:
                s.errors.pop(0)
        s.deliver("pageerror", err)
    elif t == "nav":
        url = e.get("url") or ""
        page._note_location(url)
        s.deliver("framenavigated", Frame(page, None, None, "", url, False))
    elif t in ("domcontentloaded", "load"):
        s.deliver(t, page)
    elif t == "call":
        name = e.get("name") or ""
        cid = e.get("id")
        args = e.get("args") or []
        with s.lock:
            binding = s.bindings.get(name)
        if binding is None:
            with page._context._hub.state.lock:
                binding = page._context._hub.state.bindings.get(name)

        def run() -> None:
            if binding is None:
                d: Dict[str, Any] = {"ok": True}
            else:
                fn, with_source = binding
                try:
                    if with_source:
                        v = fn({"page": page, "context": page._context, "frame": page.main_frame}, *args)
                    else:
                        v = fn(*args)
                    d = {"ok": True} if v is None else {"ok": True, "v": v}
                except Exception as err:  # noqa: BLE001 - the page's promise rejects with it
                    d = {"ok": False, "e": str(err)}
            script = f"window.__ts ? window.__ts.settle({dumps(cid)}, {dumps(d)}) : 'gone'"
            try:
                page._engine_call(script)
            except errors.Error:
                pass

        spawn(run)
    elif t in ("request", "response", "requestfailed"):
        # In proxy mode the stream reports every request; the shims' copies would double them.
        pass
    else:
        s.deliver("other", e)


def _route(ctx: "BrowserContext", request: Request, pages: List["Page"], skip_routes: bool, extended: bool) -> None:
    """Run the routes for a held request: the owning pages' first, then the
    context's; with none deciding, it continues. A redirect hop skips them.
    Extra headers go on whichever way it continues."""
    fallthrough = Overrides(headers=dict(request._headers) if extended else None)
    states: List[EventState] = [] if skip_routes else [p._events for p in pages] + [ctx._hub.state]
    for state in states:
        # Later routes take precedence, as in Playwright.
        with state.lock:
            picked = []
            for r in reversed(state.routes):
                if r["matcher"].matches(request.url) and r["times"] != 0:
                    if r["times"] is not None:
                        r["times"] -= 1
                    picked.append(r["handler"])
            state.routes = [r for r in state.routes if r["times"] != 0]
        for handler in picked:
            route = Route(request, fallthrough.copy())
            failed = False
            try:
                _call_handler(handler, route, request)
            except Exception:  # noqa: BLE001 - a failing handler aborts its request
                failed = True
            if route._state == "fell_back":
                fallthrough = route._fallthrough
                continue
            if route._state == "decided":
                return
            # Returned without deciding: the request waits, as in
            # Playwright, unless the handler failed.
            if failed:
                try:
                    route.abort()
                except errors.Error:
                    pass
            return
    try:
        Route(request, fallthrough).continue_()
    except errors.Error:
        pass


def add_route(state: EventState, matcher: UrlMatcher, handler: Callable[..., Any], times: Optional[int]) -> None:
    with state.lock:
        state.routes.append({"matcher": matcher, "handler": handler, "times": times, "id": next(_ids), "src": None})


def add_binding(state: EventState, name: str, fn: Callable[..., Any], with_source: bool) -> None:
    with state.lock:
        if name in state.bindings:
            raise errors.usage(f'Function "{name}" has been already registered')
        state.bindings[name] = (fn, with_source)


def binding_script(name: str) -> str:
    """The page script that defines binding `name` (calls go through the shims' queue)."""
    n = dumps(name)
    return (
        "(function(){if(window.top!==window)return;var ts=window.__ts;if(!ts)return;"
        f"window[{n}]=function(){{var args=[].slice.call(arguments);return new Promise(function(res,rej){{"
        "var id='b'+(++ts.seq);ts.wait[id]=function(d){if(d.ok)res(d.v);else rej(new Error(d.e));};"
        "var enc;try{enc=JSON.parse(JSON.stringify(args));}catch(e){enc=[];}"
        f"ts.ev.push({{t:'call',id:id,name:{n},args:enc}});}});}};}})();"
    )
