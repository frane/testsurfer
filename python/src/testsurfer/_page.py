"""Page: one web view in a context."""

from __future__ import annotations

import json
import threading
import time
import weakref
from typing import TYPE_CHECKING, Any, Callable, Dict, List, Optional, Union

from . import _errors as errors
from ._events import EventContextManager, EventState, add_binding, add_route, binding_script
from ._net import Response, UrlMatcher, request_test, url_test_js
from ._page_selectors import PageSelectors
from ._query import ByRole, Chain, Query, Step, TextLike, attr_query, label_query, role_query, text_query
from ._serialize import decode, dumps, encode, js_string
from ._urls import percent_decode, percent_encode, resolve_against
from ._wire import Request

if TYPE_CHECKING:
    from ._context import BrowserContext
    from ._locator import FrameLocator, Locator

# How long `goto` waits for the stream reader to hand over the document's response.
NAV_RESPONSE_GRACE = 1.0
# The longest single `vs_locate` wait; longer ones are several, so each
# stays inside the wire's request timeout.
LOCATE_CHUNK = 30.0
# How long `go_back` / `go_forward` wait for the URL to change before
# taking the move for a no-op (nothing in history).
HISTORY_SETTLE = 2.0
URL_POLL = 0.05


def _gone() -> errors.Error:
    return errors.Error("Execution context was destroyed, most likely because of a navigation", errors.CONTEXT_DESTROYED)


def _page_error(e: Any) -> errors.Error:
    """A page exception as Playwright prints it: `TypeError: Load failed`."""
    e = e if isinstance(e, dict) else {}
    name = e.get("name")
    message = e.get("message") or ""
    if isinstance(name, str) and name and name != "Error":
        message = f"{name}: {message}"
    return errors.Error(message, errors.PAGE)


class LocateRequest:
    """A locator request: the chain in wire form, an op and its arguments."""

    __slots__ = ("steps", "op", "args", "many", "first")

    def __init__(self, steps: Any, op: str, args: Any, many: bool = False, first: bool = False) -> None:
        self.steps = steps
        self.op = op
        self.args = args
        self.many = many
        self.first = first


def truthy(v: Any) -> bool:
    if v is None or v is False:
        return False
    if isinstance(v, (int, float)) and not isinstance(v, bool):
        return v == v and v != 0
    if isinstance(v, str):
        return v != ""
    return True


def fmt_num(v: float) -> str:
    """A number as the Rust client prints it: `100`, `100.5`."""
    v = float(v)
    if v.is_integer():
        return str(int(v))
    return repr(v)


def fmt_coord(v: float) -> str:
    return fmt_num(round(v * 100.0) / 100.0)


class Page(PageSelectors):
    """One page (a web view). Methods may be called from any thread."""

    def __init__(self, context: "BrowserContext", page_id: Optional[str] = None, url: str = "about:blank") -> None:
        b = context._browser
        o = b._options
        self._wire = b._wire
        self._session_id = context._session_id
        self._context = context
        self._timeouts = dict(context._timeouts)
        self._input_mode = o["input_mode"]
        self._base_url = context._base_url
        self._test_id_attribute = o["test_id_attribute"] or "data-testid"
        self._viewport = context._viewport
        self._dpr = context._dpr
        self._open_lock = threading.RLock()
        self._page_id = page_id
        self._token = ""
        self._last_href = url
        self._closed = False
        # The mouse's position and where it was pressed (`page.mouse`).
        self._pointer = {"at": (0.0, 0.0), "pressed_at": None}
        self._events = EventState()
        self._opener: Optional["weakref.ref[Page]"] = None
        self._init_scripts: List[str] = []
        # Sockets, socket routes and workers (see `_hooks`).
        self._hooks: Dict[str, Any] = {"sockets": {}, "routed": {}, "routes": [], "workers": {}}
        self._hooks_lock = threading.Lock()
        self._video: Any = None
        self._video_dir: Optional[str] = None
        from ._input import Keyboard, Mouse

        self._keyboard = Keyboard(self)
        self._mouse = Mouse(self)

    def __repr__(self) -> str:
        return f"<Page url={self.url!r}>"

    @classmethod
    def _adopt(cls, context: "BrowserContext", page_id: str, url: str) -> "Page":
        """A page the daemon opened on its own (a popup), already at `url`."""
        p = cls(context, page_id, url)
        context._hub.register(page_id, p)
        return p

    # --- plumbing -----------------------------------------------------

    def _note_location(self, href: str) -> None:
        self._last_href = href

    def _set_token(self, token: str) -> None:
        self._token = token

    def _ensure_open(self) -> str:
        """The page id, opening a blank web view if the page has none yet."""
        with self._open_lock:
            if self._page_id is not None:
                return self._page_id
            if self._closed:
                raise errors.usage("Target page, context or browser has been closed")
            self._page_id = self._open_view("about:blank")
            return self._page_id

    def _all_init_scripts(self) -> List[str]:
        """The context's init scripts, then this page's."""
        return [*self._context._init_scripts, *self._init_scripts]

    def _open_view(self, url: str) -> str:
        """Open a web view at `url`, sized to the page's viewport. Init
        scripts must be in place before the first document, so a page
        with any opens blank, installs them, then loads."""
        scripts = self._all_init_scripts()
        first = url if not scripts else "about:blank"
        resp = self._wire.call(Request("vs_open").arg(first).flag("session", self._session_id))
        if not resp.body:
            raise errors.Error(f"vs_open returned no page id for {url}", errors.DAEMON)
        pid = resp.body[0]
        self._set_token(resp.token)
        self._context._hub.register(pid, self)
        self._apply_viewport(pid)
        rv = self._context._record_video
        if rv is not None:
            from ._recording import begin_video

            begin_video(self, pid, rv)
        for s in scripts:
            self._wire.call(Request("vs_init_script").arg(pid).arg(s).flag("session", self._session_id))
        if first != url:
            nav = self._wire.call(Request("vs_goto").arg(pid).arg(url).flag("session", self._session_id))
            self._set_token(nav.token)
        self._note_location(url)
        return pid

    def _apply_viewport(self, page_id: str) -> None:
        if self._viewport is not None:
            w, h = self._viewport
            req = Request("vs_viewport").arg(page_id).arg(f"{w}x{h}").flag("session", self._session_id).flag("dpr", fmt_num(self._dpr))
            self._wire.call(req)

    def _engine_call(self, body: str, frame: Optional[str] = None) -> Any:
        """Run `body` (an expression that may use the engine as `E`) in the
        page, or the subframe with URL `frame`; its value, decoded."""
        page_id = self._ensure_open()
        req = Request("vs_engine").arg(page_id).arg(body).flag("session", self._session_id)
        if frame is not None:
            req.flag("frame", frame)
        resp = self._wire.call(req)
        line = resp.result_line()
        if line is None:
            raise errors.Error("vs_engine sent no result", errors.DAEMON)
        r = json.loads(line)
        if r is None or (isinstance(r, dict) and r.get("gone") is True):
            raise _gone()
        if frame is None and isinstance(r.get("u"), str):
            self._note_location(r["u"])
        if "e" in r:
            raise _page_error(r["e"])
        return decode(r.get("v"))

    def _locate(
        self,
        req: LocateRequest,
        wait: bool = False,
        timeout: float = 0,
        func: Optional[str] = None,
        handlers: Optional[List[Any]] = None,
        click: Optional[Dict[str, Any]] = None,
    ) -> Dict[str, Any]:
        """One locator request; with `wait`, the daemon retries until the
        element is ready. `timeout` is in milliseconds; zero waits without a limit."""
        page_id = self._ensure_open()
        deadline = None if timeout <= 0 else time.monotonic() + timeout / 1000.0
        while True:
            if deadline is None:
                chunk = LOCATE_CHUNK
            else:
                chunk = min(max(deadline - time.monotonic(), 0.001), LOCATE_CHUNK)
            body: Dict[str, Any] = {"steps": req.steps, "op": req.op, "args": req.args, "wait": wait}
            if req.many:
                body["many"] = True
            if req.first:
                body["first"] = True
            if func is not None:
                body["fn"] = func
            if handlers:
                body["handlers"] = handlers
            if click is not None:
                body["click"] = click
            ms = int(chunk * 1000) if wait else 0
            call = Request("vs_locate").arg(page_id).arg(dumps(body)).flag("session", self._session_id).flag("timeout", ms)
            resp = self._wire.call(call)
            line = resp.result_line()
            if line is None:
                raise errors.Error("vs_locate sent no result", errors.DAEMON)
            r = json.loads(line)
            if not isinstance(r, dict):
                r = {}
            if r.get("gone"):
                raise _gone()
            if isinstance(r.get("u"), str):
                self._note_location(r["u"])
            if r.get("e") is not None:
                raise _page_error(r["e"])
            r["v"] = decode(r.get("v"))
            r["sample"] = decode(r.get("sample"))
            if r.get("clicks") is not None:
                r["token"] = resp.token
                r["change"] = resp.after_result()
            # A chunk of a longer wait ran out: wait on.
            if r.get("timeout") and (deadline is None or time.monotonic() < deadline):
                continue
            return r

    def _locate_waiting(self, req: LocateRequest, timeout: float, func: Optional[str] = None, click: Optional[Dict[str, Any]] = None) -> Dict[str, Any]:
        """A locator request the daemon waits on until the element is ready,
        more than one matches, or `timeout` (ms) runs out."""
        r = self._locate(req, wait=True, timeout=timeout, func=func, click=click)
        if r.get("clicks") is not None and r.get("token"):
            self._set_token(r["token"])
        return r

    def _mark_closed(self) -> None:
        """The page closed itself (`window.close()`)."""
        self._closed = True

    def _closed_by_itself(self, e: errors.Error) -> bool:
        """Whether `e` came from a popup closing itself under the call: the
        daemon no longer knows the page, and its close event arrives within a second."""
        if e.daemon_code != "NOT_FOUND" or "page=" not in e.message or self.opener() is None:
            return False
        deadline = time.monotonic() + 1.0
        while not self._closed and time.monotonic() < deadline:
            time.sleep(0.02)
        return self._closed

    def _install_init_script(self, source: str) -> None:
        """Install `source` as a document-start script, if the page has a web view."""
        pid = self._page_id
        if pid is not None:
            self._wire.call(Request("vs_init_script").arg(pid).arg(source).flag("session", self._session_id))

    def _resolve_url(self, url: str) -> str:
        return resolve_against(self._base_url, url)

    def _need_events(self, what: str) -> None:
        if not self._context._events_on:
            raise errors.usage(f"{what} needs an intercepting context (the default for new_context)")

    # --- the page -----------------------------------------------------

    @property
    def context(self) -> "BrowserContext":
        """The context this page belongs to."""
        return self._context

    def opener(self) -> Optional["Page"]:
        """The page that opened this one, for a popup."""
        return self._opener() if self._opener is not None else None

    @property
    def url(self) -> str:
        """The page's URL as of the last call into it (actions, reads and
        navigations all refresh it), as Playwright's `page.url`."""
        href = self._last_href
        # WebKit percent-encodes data: URLs; show them as written.
        if href.startswith("data:"):
            return percent_decode(href)
        return href

    def goto(self, url: str, timeout: Optional[float] = None, wait_until: Optional[str] = None, referer: Optional[str] = None) -> Optional[Response]:
        """Navigate to `url` (relative to the base URL when one is set) and
        wait for it to load. Returns the main document's response, after
        redirects, in a context with events; None otherwise."""
        del timeout, wait_until, referer  # the daemon waits for the load itself
        url = self._resolve_url(url)
        ctx = self._context
        events = ctx._events_on
        hub = ctx._hub
        with self._open_lock:
            if self._closed:
                raise errors.usage("page.goto: Target page, context or browser has been closed")
            # With events, the page joins the hub before its document's
            # request, so open blank first.
            if self._page_id is None and events:
                self._page_id = self._open_view("about:blank")
                # Routes and extra headers set before the page existed hold requests now.
                hub.sync_routing(self._wire, self._session_id)
            if self._page_id is not None:
                pid = self._page_id
                with hub.lock:
                    hub.last_nav.pop(pid, None)
                req = Request("vs_goto").arg(pid).arg(url).flag("session", self._session_id)
                try:
                    resp = self._wire.call(req)
                except errors.Error as e:
                    raise navigation_error(url, e) from None
                self._set_token(resp.token)
                self._note_location(url)
            else:
                try:
                    pid = self._open_view(url)
                except errors.Error as e:
                    raise navigation_error(url, e) from None
                self._page_id = pid
        # The engine reports the URL as loaded, which a redirect changes.
        try:
            href = self._engine_call("location.href")
            if isinstance(href, str):
                self._note_location(href)
        except errors.Error:
            pass
        if not events or url.startswith("about:") or url.startswith("data:"):
            return None
        # The response line is on the stream before the load ends; the
        # reader may not have handed it over yet.
        deadline = time.monotonic() + NAV_RESPONSE_GRACE
        while True:
            with hub.lock:
                r = hub.last_nav.get(pid)
            if r is not None:
                return r
            if time.monotonic() >= deadline:
                return None
            time.sleep(0.005)

    def set_extra_http_headers(self, headers: Dict[str, str]) -> None:
        """Headers every later request of the page carries."""
        self._events.extra_headers = {k.lower(): str(v) for k, v in headers.items()}
        self._context._hub.sync_routing(self._wire, self._session_id)

    def title(self) -> str:
        """The document's title."""
        return self.evaluate("document.title")

    def content(self) -> str:
        """The document's HTML, doctype included."""
        return self.evaluate(
            "(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()"
        )

    def set_content(self, html: str, timeout: Optional[float] = None, wait_until: Optional[str] = None) -> None:
        """Replace the document with `html`; its scripts run. On an http(s)
        page the document is rewritten in place, keeping its origin;
        otherwise the page loads the HTML as a data: URL."""
        del wait_until
        here = self.url if self._page_id is not None else ""
        if here.startswith("http:") or here.startswith("https:"):
            self.evaluate(f"(document.open(), document.write({js_string(html)}), document.close(), 'ok')")
            self.wait_for_function("document.readyState === 'complete'", timeout=timeout if timeout is not None else self._timeouts["navigation"])
            return
        self.goto("data:text/html;charset=utf-8," + percent_encode(html))

    def evaluate(self, expression: str, arg: Any = None) -> Any:
        """Run `expression` in the page: an expression, or a function source
        called with `arg`. Promises are awaited."""
        try:
            a = encode(arg)
        except TypeError as e:
            raise errors.usage(f"page.evaluate: {e}") from None
        body = f"(function(){{var v=({expression});return typeof v==='function'?v(E.des({dumps(a)})):v;}})()"
        return self._engine_call(body)

    def evaluate_handle(self, expression: str, arg: Any = None) -> Any:
        """Like `evaluate`, but keeps the result in the page and returns a handle to it."""
        from ._handle import JSHandle

        try:
            a = encode(arg)
        except TypeError as e:
            raise errors.usage(f"page.evaluateHandle: {e}") from None
        body = f"(function(){{var v=({expression});return typeof v==='function'?v(E.des({dumps(a)})):v;}})()"
        return JSHandle._adopt(self, body)

    def wait_for_function(self, expression: str, arg: Any = None, timeout: Optional[float] = None, polling: Any = None) -> Any:
        """Poll `expression` until it is truthy; returns its value."""
        del polling
        budget = self._timeouts["action"] if timeout is None else timeout
        deadline = time.monotonic() + budget / 1000.0
        while True:
            v = self.evaluate(expression, arg)
            if truthy(v):
                return v
            if time.monotonic() >= deadline:
                raise errors.TimeoutError(f"page.waitForFunction: Timeout {int(budget)}ms exceeded.")
            time.sleep(0.016)

    def wait_for_timeout(self, timeout: float) -> None:
        """Wait for `timeout` milliseconds. Prefer a web-first assertion: it waits only as long as it must."""
        time.sleep(timeout / 1000.0)

    def set_viewport_size(self, viewport_size: Dict[str, int]) -> None:
        """Resize the page: `{"width": 400, "height": 300}`."""
        self._viewport = (int(viewport_size["width"]), int(viewport_size["height"]))
        if self._page_id is not None:
            self._apply_viewport(self._page_id)

    @property
    def viewport_size(self) -> Optional[Dict[str, int]]:
        """The page size in CSS pixels, when one is set."""
        if self._viewport is None:
            return None
        return {"width": self._viewport[0], "height": self._viewport[1]}

    def set_default_timeout(self, timeout: float) -> None:
        """How long actions and waits wait, in milliseconds."""
        self._timeouts["action"] = timeout

    def set_default_navigation_timeout(self, timeout: float) -> None:
        self._timeouts["navigation"] = timeout

    def screenshot(self, path: Optional[str] = None, full_page: bool = False, clip: Optional[Dict[str, float]] = None, **_: Any) -> bytes:
        """A PNG of the viewport (or the whole page with `full_page`, or
        `clip` in CSS px), at the page's device scale factor."""
        data = self._capture(full_page, clip)
        if path is not None:
            _write(path, data)
        return data

    def _capture(self, full_page: bool, clip: Optional[Dict[str, float]]) -> bytes:
        pid = self._ensure_open()
        # At the page's own devicePixelRatio, which the screen may fix.
        req = Request("vs_capture").arg(pid).flag("session", self._session_id).flag("scale", "device")
        if full_page:
            req.flag("full-page")
        if clip is not None:
            req.flag("clip", ",".join(fmt_num(clip[k]) for k in ("x", "y", "width", "height")))
        resp = self._wire.call(req)
        return read_capture(resp.body)

    def pdf(self, **_: Any) -> bytes:
        """PDF generation needs Chromium, as in Playwright on WebKit."""
        raise errors.usage("page.pdf: PDF generation is only supported for Headless Chromium")

    def close(self, run_before_unload: Optional[bool] = None, reason: Optional[str] = None) -> None:
        """Close the page's web view."""
        del run_before_unload, reason
        with self._open_lock:
            self._closed = True
            pid, self._page_id = self._page_id, None
        if pid is not None:
            from ._recording import finish_video

            finish_video(self, pid)
            try:
                self._wire.call(Request("vs_close").arg(pid).flag("session", self._session_id))
            except errors.Error:
                pass
        self._events.close()

    def is_closed(self) -> bool:
        return self._closed

    def add_init_script(self, script: Optional[str] = None, path: Optional[str] = None) -> None:
        """A script the page runs at the start of each later document, before its own scripts."""
        source = _script_source(script, path)
        self._init_scripts.append(source)
        self._install_init_script(source)

    def bring_to_front(self) -> None:
        """Every page is its own web view; there is nothing to raise."""

    # --- locators -----------------------------------------------------

    def _root(self, query: Query) -> "Locator":
        from ._locator import Locator

        return Locator(self, Chain([Step(query)]))

    def locator(
        self,
        selector: str,
        has_text: Optional[TextLike] = None,
        has_not_text: Optional[TextLike] = None,
        has: Optional["Locator"] = None,
        has_not: Optional["Locator"] = None,
    ) -> "Locator":
        """Elements matching a Playwright selector (CSS, `text=`, `role=`, `>>` chains, ...)."""
        from ._locator import Locator
        from ._selector import steps

        loc = Locator(self, steps(selector))
        return loc._filtered(has_text, has_not_text, has, has_not, None)

    def get_by_role(
        self,
        role: str,
        checked: Optional[Union[bool, str]] = None,
        disabled: Optional[bool] = None,
        expanded: Optional[bool] = None,
        include_hidden: Optional[bool] = None,
        level: Optional[int] = None,
        name: Optional[TextLike] = None,
        pressed: Optional[Union[bool, str]] = None,
        selected: Optional[bool] = None,
        exact: Optional[bool] = None,
    ) -> "Locator":
        """Elements by ARIA role and options, as `getByRole`."""
        return self._root(role_query(role, ByRole(name, exact, checked, disabled, expanded, include_hidden, level, pressed, selected)))

    def get_by_text(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        """Elements containing `text` (case-insensitive substring), or whose
        whole text is `text` with `exact=True`; a pattern as given."""
        return self._root(text_query(text, exact=bool(exact)))

    def get_by_label(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        """Form controls by their label (or aria-label, aria-labelledby)."""
        return self._root(label_query(text, exact=bool(exact)))

    def get_by_placeholder(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._root(attr_query("getByPlaceholder", "placeholder", text, bool(exact)))

    def get_by_alt_text(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._root(attr_query("getByAltText", "alt", text, bool(exact)))

    def get_by_title(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._root(attr_query("getByTitle", "title", text, bool(exact)))

    def get_by_test_id(self, test_id: TextLike) -> "Locator":
        """Elements by test id (`data-testid`, or the launch option's attribute)."""
        return self._root(attr_query("getByTestId", self._test_id_attribute, test_id, True))

    def frame_locator(self, selector: str) -> "FrameLocator":
        """Locators inside the iframe `selector` matches."""
        from ._locator import FrameLocator

        return FrameLocator(self.locator(selector))

    # --- frames -------------------------------------------------------

    @property
    def main_frame(self) -> Any:
        from ._frame import Frame

        return Frame(self, None, None, "", self.url, False)

    @property
    def frames(self) -> List[Any]:
        """The main frame and every iframe, depth first."""
        from ._frame import Frame

        out = [self.main_frame]
        rows = self._engine_call("E.frames()")
        for row in rows or []:
            if not isinstance(row, list) or not row or not isinstance(row[0], int):
                continue
            parent = row[1] if len(row) > 1 and isinstance(row[1], int) else None
            name = row[2] if len(row) > 2 and isinstance(row[2], str) else ""
            url = row[3] if len(row) > 3 and isinstance(row[3], str) else ""
            cross = len(row) > 4 and row[4] == 1
            out.append(Frame(self, row[0], parent, name, url, cross, out))
        for f in out:
            f._siblings = out
        return out

    def frame(self, name: Optional[str] = None, url: Optional[TextLike] = None) -> Any:
        """The frame with this name, or whose URL matches."""
        m = UrlMatcher(url, self._resolve_url) if url is not None else None
        for f in self.frames:
            if name is not None and f.name == name:
                return f
            if m is not None and m.matches(f.url):
                return f
        return None

    def wait_for_load_state(self, state: Optional[str] = None, timeout: Optional[float] = None) -> None:
        """Wait until the page has loaded. `goto` already waits; this is for
        a page that navigated by itself."""
        test = "document.readyState !== 'loading'" if state == "domcontentloaded" else "document.readyState === 'complete'"
        self.wait_for_function(test, timeout=timeout if timeout is not None else self._timeouts["navigation"])

    # --- navigation ---------------------------------------------------

    def wait_for_url(self, url: Any, timeout: Optional[float] = None, wait_until: Optional[str] = None) -> None:
        """Wait until the URL matches (an exact URL, a `**` glob, a pattern, or a predicate)."""
        del wait_until
        budget = self._timeouts["navigation"] if timeout is None else timeout
        deadline = time.monotonic() + budget / 1000.0
        if callable(url) and not isinstance(url, str) and not hasattr(url, "pattern"):
            script = None
        else:
            script = f"(function(){{var u=location.href;return [u, {url_test_js(url, self._resolve_url)}];}})()"
        now = ""
        while True:
            try:
                if script is None:
                    now = self.evaluate("location.href")
                    if url(now):
                        return
                else:
                    now, hit = self.evaluate(script)
                    if hit:
                        return
            except errors.Error:
                pass
            if time.monotonic() >= deadline:
                raise errors.TimeoutError(f"page.waitForURL: Timeout {int(budget)}ms exceeded; URL is {now}")
            time.sleep(URL_POLL)

    def go_back(self, timeout: Optional[float] = None, wait_until: Optional[str] = None) -> None:
        """History back; returns once the URL changed (or at once when there is no history)."""
        self._history_move(-1)

    def go_forward(self, timeout: Optional[float] = None, wait_until: Optional[str] = None) -> None:
        self._history_move(1)

    def _history_move(self, delta: int) -> None:
        before = self.evaluate("location.href")
        self.evaluate(f"(history.go({delta}), 'ok')")
        deadline = time.monotonic() + HISTORY_SETTLE
        while time.monotonic() < deadline:
            time.sleep(URL_POLL)
            try:
                if self.evaluate("location.href") != before:
                    break
            except errors.Error:
                pass

    def reload(self, timeout: Optional[float] = None, wait_until: Optional[str] = None) -> Optional[Response]:
        """Load the current URL again."""
        here = self.evaluate("location.href")
        return self.goto(here)

    # --- input --------------------------------------------------------

    @property
    def keyboard(self) -> Any:
        return self._keyboard

    @property
    def mouse(self) -> Any:
        return self._mouse

    # --- events -------------------------------------------------------

    def on(self, event: str, f: Callable[..., Any]) -> None:
        """Call `f` for every `event` this page reports: `console`,
        `pageerror`, `request`, `response`, `requestfinished`,
        `requestfailed`, `popup`, `dialog`, `framenavigated`,
        `domcontentloaded`, `load`, `close`, `crash`, `download`,
        `websocket`, `worker` or `filechooser`. A `dialog` handler answers
        the dialog; with none, dialogs are dismissed."""
        if event == "dialog":
            with self._events.lock:
                self._events.dialogs.append((f, False))
            return
        self._events.add_listener(event, f)

    def once(self, event: str, f: Callable[..., Any]) -> None:
        """`on`, for the next `event` only."""
        if event == "dialog":
            with self._events.lock:
                self._events.dialogs.append((f, True))
            return
        self._events.add_listener(event, f, once=True)

    def remove_listener(self, event: str, f: Callable[..., Any]) -> None:
        self._events.remove_listener(event, f)

    off = remove_listener

    def _event_timeout(self, timeout: Optional[float]) -> float:
        return self._timeouts["action"] if timeout is None else timeout

    def wait_for_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> Any:
        """The next `event` (that `predicate` accepts). It counts from this
        call on; to catch an event an action causes, use `expect_event`."""
        with self.expect_event(event, predicate, timeout) as info:
            pass
        return info.value

    def expect_event(self, event: str, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        """`with page.expect_event("popup") as info: <action>`, then `info.value`."""
        return EventContextManager(self._events, event, predicate, self._event_timeout(timeout), "page.waitForEvent")

    def expect_popup(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("popup", predicate, timeout)

    def expect_download(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("download", predicate, timeout)

    def expect_console_message(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("console", predicate, timeout)

    def expect_websocket(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("websocket", predicate, timeout)

    def expect_worker(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("worker", predicate, timeout)

    def expect_file_chooser(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("filechooser", predicate, timeout)

    def expect_request(self, url_or_predicate: Any, timeout: Optional[float] = None) -> "EventContextManager":
        """The next request whose URL matches (or that the predicate accepts)."""
        return self.expect_event("request", request_test(url_or_predicate, self._resolve_url), timeout)

    def expect_response(self, url_or_predicate: Any, timeout: Optional[float] = None) -> "EventContextManager":
        """The next response whose URL matches (or that the predicate accepts)."""
        return self.expect_event("response", request_test(url_or_predicate, self._resolve_url), timeout)

    def expect_request_finished(self, predicate: Optional[Callable[[Any], bool]] = None, timeout: Optional[float] = None) -> "EventContextManager":
        return self.expect_event("requestfinished", predicate, timeout)

    def wait_for_request(self, url_or_predicate: Any, timeout: Optional[float] = None) -> Any:
        with self.expect_request(url_or_predicate, timeout) as info:
            pass
        return info.value

    def wait_for_response(self, url_or_predicate: Any, timeout: Optional[float] = None) -> Any:
        with self.expect_response(url_or_predicate, timeout) as info:
            pass
        return info.value

    def console_messages(self) -> List[Any]:
        """Up to 200 recent console messages."""
        with self._events.lock:
            return list(self._events.console)

    def page_errors(self) -> List[Any]:
        """Up to 200 recent uncaught errors."""
        with self._events.lock:
            return list(self._events.errors)

    def requests(self) -> List[Any]:
        """Up to 100 recent requests."""
        with self._events.lock:
            return list(self._events.requests)

    # --- routes and bindings ------------------------------------------

    def route(self, url: Any, handler: Callable[..., Any], times: Optional[int] = None) -> None:
        """Answer every request of this page whose URL matches with
        `handler(route)` (or `handler(route, request)`): a `**` glob, an
        exact URL, a pattern or a predicate. Later routes go first."""
        self._need_events("page.route")
        add_route(self._events, UrlMatcher(url, self._resolve_url), handler, times)
        self._context._hub.sync_routing(self._wire, self._session_id)

    def unroute(self, url: Any, handler: Optional[Callable[..., Any]] = None) -> None:
        """Remove the routes for `url` (only `handler`'s, when given)."""
        _unroute(self._events, url, handler, self._resolve_url)
        self._context._hub.sync_routing(self._wire, self._session_id)

    def unroute_all(self, behavior: Optional[str] = None) -> None:
        """Remove every route of this page."""
        with self._events.lock:
            self._events.routes = []
        self._context._hub.sync_routing(self._wire, self._session_id)

    def route_from_har(self, har: str, url: Optional[str] = None, not_found: Optional[str] = None, update: Optional[bool] = None, **_: Any) -> None:
        """Answer requests from a HAR file, before any route. The daemon
        replays per session, so the page's context answers from it too."""
        self._context.route_from_har(har, url=url, not_found=not_found, update=update)

    def expose_function(self, name: str, callback: Callable[..., Any]) -> None:
        """Make `name(...args)` in the page call `callback(*args)` here and
        resolve with its result, as Playwright's `exposeFunction`. Survives navigations."""
        self._expose(name, callback, False)

    def expose_binding(self, name: str, callback: Callable[..., Any], handle: Optional[bool] = None) -> None:
        """Like `expose_function`; `callback` gets a source dict (`page`, `context`, `frame`) first."""
        self._expose(name, callback, True)

    def _expose(self, name: str, callback: Callable[..., Any], with_source: bool) -> None:
        self._need_events("page.exposeFunction")
        add_binding(self._events, name, callback, with_source)
        script = binding_script(name)
        self.add_init_script(script)
        if self._page_id is not None:
            try:
                self.evaluate(f"({script}, 0)")
            except errors.Error:
                pass

    # --- the rest lives in feature modules ----------------------------

    @property
    def request(self) -> Any:
        """API requests that share the page's context cookies."""
        return self._context.request

    @property
    def clock(self) -> Any:
        """Fake time for this page."""
        from ._clock import Clock

        return Clock(page=self)

    @property
    def local_storage(self) -> Any:
        """The page's localStorage, for its current origin."""
        from ._storage import WebStorage

        return WebStorage(self, "localStorage")

    @property
    def session_storage(self) -> Any:
        """The page's sessionStorage, for its current origin."""
        from ._storage import WebStorage

        return WebStorage(self, "sessionStorage")

    @property
    def video(self) -> Any:
        """The page's video, when its context records them."""
        return self._video

    @property
    def screencast(self) -> Any:
        """Screencast frames, video and annotations for this page."""
        from ._recording import Screencast

        return Screencast(self)

    @property
    def workers(self) -> List[Any]:
        """The page's running workers."""
        with self._hooks_lock:
            return list(self._hooks["workers"].values())

    def _worker(self, wid: int) -> Any:
        with self._hooks_lock:
            return self._hooks["workers"].get(wid)

    def route_web_socket(self, url: Any, handler: Callable[..., Any]) -> None:
        """Answer the page's WebSockets whose URL matches with `handler`
        instead of the server (later routes go first)."""
        from ._hooks import route_web_socket

        route_web_socket(self, url, handler)

    def emulate_media(
        self,
        media: Optional[str] = None,
        color_scheme: Optional[str] = None,
        reduced_motion: Optional[str] = None,
        forced_colors: Optional[str] = None,
        contrast: Optional[str] = None,
    ) -> None:
        """Emulate media features for this page. None leaves one as it is."""
        from ._emulation import emulate_media

        emulate_media(self, media, color_scheme, reduced_motion, forced_colors, contrast)

    def aria_snapshot(self, timeout: Optional[float] = None) -> str:
        """The whole page's accessibility tree as template text."""
        from ._aria import aria

        return aria(self, None, None, 0)["text"]


def _unroute(state: EventState, url: Any, handler: Optional[Callable[..., Any]], resolve: Callable[[str], str]) -> None:
    probe = UrlMatcher(url, resolve)
    with state.lock:
        keep = []
        for r in state.routes:
            m = r["matcher"]
            same = (m._exact, getattr(m._re, "pattern", None), m._fn) == (probe._exact, getattr(probe._re, "pattern", None), probe._fn)
            if same and (handler is None or r["handler"] == handler):
                continue
            keep.append(r)
        state.routes = keep


def _script_source(script: Optional[str], path: Optional[str]) -> str:
    if path is not None:
        with open(path, encoding="utf-8") as f:
            return f.read()
    if script is None:
        raise errors.usage("add_init_script: give a script or a path")
    return script


def _write(path: str, data: bytes) -> None:
    import os

    d = os.path.dirname(os.path.abspath(path))
    os.makedirs(d, exist_ok=True)
    with open(path, "wb") as f:
        f.write(data)


def navigation_error(url: str, e: errors.Error) -> errors.Error:
    """A navigation failure as Playwright reports one."""
    if e.kind == errors.DAEMON and e.daemon_code == "TIMEOUT":
        return errors.TimeoutError(f'page.goto: Timeout exceeded navigating to "{url}"')
    return errors.make(e.kind, f'page.goto: {e.message} navigating to "{url}"')


def read_capture(body: List[str]) -> bytes:
    """The PNG a `vs_capture` wrote: its body's first line is the file."""
    path = body[0].strip() if body else ""
    if not path:
        raise errors.Error("vs_capture returned no path", errors.DAEMON)
    with open(path, "rb") as f:
        return f.read()
