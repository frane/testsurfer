"""Locators: lazy, re-resolving element queries.

A locator holds a chain of queries, never an element. Each action and
read resolves the chain again in the page, so locators survive
re-renders and navigations. One-element operations are strict: more
than one match fails unless `first`, `last` or `nth` picks one. Actions
wait, in the daemon, until the element is attached, visible, enabled and
not covered, then act with trusted native input.
"""

from __future__ import annotations

import base64
import os
import sys
import tempfile
import time
from typing import TYPE_CHECKING, Any, Dict, List, Optional, Sequence, Union

from . import _errors as errors
from ._net import _mime_of
from ._page import LocateRequest, fmt_coord
from ._query import ByRole, Chain, Filter, Query, Step, TextLike, attr_query, label_query, role_query, text_query
from ._serialize import encode
from ._wire import Request

if TYPE_CHECKING:
    from ._page import Page


def _modifier_wire(m: str) -> str:
    if m == "ControlOrMeta":
        return "meta" if sys.platform == "darwin" else "ctrl"
    if m == "Control":
        return "ctrl"
    return m.lower()


def _files_payload(files: Any, what: str) -> List[Dict[str, Any]]:
    """Paths, or `{"name", "mimeType", "buffer"}` dicts, as name, MIME type and bytes."""
    if files is None:
        return []
    if isinstance(files, (str, os.PathLike, dict)):
        files = [files]
    out = []
    for f in files:
        if isinstance(f, dict):
            buf = f.get("buffer", b"")
            if isinstance(buf, str):
                buf = buf.encode("utf-8")
            out.append({"name": f.get("name", ""), "mimeType": f.get("mimeType", f.get("mime_type", "")), "bytes": bytes(buf), "path": None})
        else:
            p = os.fspath(f)
            try:
                with open(p, "rb") as fh:
                    data = fh.read()
            except OSError as e:
                raise errors.usage(f"{what}: {p}: {e}") from None
            out.append({"name": os.path.basename(p), "mimeType": _mime_of(p), "bytes": data, "path": p})
    return out


class Locator:
    """A set of elements a chain of queries finds."""

    def __init__(self, page: "Page", chain: Chain, description: Optional[str] = None) -> None:
        self._page = page
        self._chain = chain
        self._description = description

    def __str__(self) -> str:
        """The locator in Playwright's notation, as error messages print it."""
        return self._description if self._description is not None else self._chain.describe()

    def __repr__(self) -> str:
        return f"<Locator {self}>"

    @property
    def page(self) -> "Page":
        """The page this locator belongs to."""
        return self._page

    def _with(self, chain: Chain) -> "Locator":
        return Locator(self._page, chain)

    def _timeout(self, t: Optional[float]) -> float:
        return self._page._timeouts["action"] if t is None else t

    def describe(self, description: str) -> "Locator":
        """The same locator, printed as `description` in messages."""
        return Locator(self._page, self._chain, description)

    # --- narrowing ----------------------------------------------------

    @property
    def first(self) -> "Locator":
        return self.nth(0)

    @property
    def last(self) -> "Locator":
        return self.nth(-1)

    def nth(self, index: int) -> "Locator":
        """The match at `index`; negative counts from the end."""
        return self._with(self._chain.with_index(index))

    def filter(
        self,
        has_text: Optional[TextLike] = None,
        has_not_text: Optional[TextLike] = None,
        has: Optional["Locator"] = None,
        has_not: Optional["Locator"] = None,
        visible: Optional[bool] = None,
    ) -> "Locator":
        """Only the matches that pass the filter."""
        return self._with(
            self._chain.with_filter(
                Filter(has_text, has_not_text, None if has is None else has._chain, None if has_not is None else has_not._chain, visible)
            )
        )

    def _filtered(self, has_text: Any, has_not_text: Any, has: Any, has_not: Any, visible: Any) -> "Locator":
        if has_text is None and has_not_text is None and has is None and has_not is None and visible is None:
            return self
        return self.filter(has_text, has_not_text, has, has_not, visible)

    def and_(self, locator: "Locator") -> "Locator":
        """Matches of both this and `locator`."""
        return self._with(Chain([Step(Query("and", l=self._chain, r=locator._chain))]))

    def or_(self, locator: "Locator") -> "Locator":
        """Matches of this or `locator`."""
        return self._with(Chain([Step(Query("or", l=self._chain, r=locator._chain))]))

    def locator(
        self,
        selector_or_locator: Union[str, "Locator"],
        has_text: Optional[TextLike] = None,
        has_not_text: Optional[TextLike] = None,
        has: Optional["Locator"] = None,
        has_not: Optional["Locator"] = None,
    ) -> "Locator":
        """Elements inside this one's matches that the selector (or locator) finds."""
        from ._selector import steps

        inner = selector_or_locator._chain if isinstance(selector_or_locator, Locator) else steps(selector_or_locator)
        return self._with(self._chain.then_all(inner))._filtered(has_text, has_not_text, has, has_not, None)

    @property
    def content_frame(self) -> "FrameLocator":
        """The document of the iframe this locator matches."""
        return FrameLocator(self)

    def _content(self) -> "Locator":
        return self._with(self._chain.then(Step(Query("frame"))))

    def frame_locator(self, selector: str) -> "FrameLocator":
        """Locators inside the iframe this locator's `selector` finds."""
        return FrameLocator(self.locator(selector))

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
        return self._with(self._chain.then(Step(role_query(role, ByRole(name, exact, checked, disabled, expanded, include_hidden, level, pressed, selected)))))

    def get_by_text(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._with(self._chain.then(Step(text_query(text, exact=bool(exact)))))

    def get_by_label(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._with(self._chain.then(Step(label_query(text, exact=bool(exact)))))

    def get_by_placeholder(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._with(self._chain.then(Step(attr_query("getByPlaceholder", "placeholder", text, bool(exact)))))

    def get_by_alt_text(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._with(self._chain.then(Step(attr_query("getByAltText", "alt", text, bool(exact)))))

    def get_by_title(self, text: TextLike, exact: Optional[bool] = None) -> "Locator":
        return self._with(self._chain.then(Step(attr_query("getByTitle", "title", text, bool(exact)))))

    def get_by_test_id(self, test_id: TextLike) -> "Locator":
        return self._with(self._chain.then(Step(attr_query("getByTestId", self._page._test_id_attribute, test_id, True))))

    # --- engine calls -------------------------------------------------

    def _steps(self) -> Any:
        try:
            return self._chain.wire_checked()
        except ValueError as e:
            raise errors.Error(str(e), errors.PAGE) from None

    def _request(self, op: str, args: Any) -> LocateRequest:
        return LocateRequest(self._steps(), op, args)

    def _strict_error(self, api: str, r: Dict[str, Any]) -> errors.Error:
        lines = "\n".join(f"    {i + 1}) {p}" for i, p in enumerate(r.get("strict") or []))
        return errors.Error(
            f"{api}: Error: strict mode violation: {self} resolved to {r.get('n') or 0} elements:\n{lines}\n",
            errors.STRICT_MODE,
        )

    def _settled(self, api: str, budget: float, r: Dict[str, Any]) -> Any:
        """The value of a waited-on reply, or the error Playwright gives for it."""
        if r.get("k") == "strict":
            raise self._strict_error(api, r)
        if r.get("k") == "ok":
            return r.get("v")
        why = f"\n  - {r['why']}" if r.get("why") else ""
        raise errors.TimeoutError(f"{api}: Timeout {int(budget)}ms exceeded.\nCall log:\n  - waiting for {self}{why}")

    def _wait_one(self, api: str, op: str, args: Any, timeout: Optional[float] = None, func: Optional[str] = None) -> Any:
        """Wait for one element and run `op` on it, as the daemon judges it ready."""
        budget = self._timeout(timeout)
        r = self._page._locate_waiting(self._request(op, args), budget, func=func)
        return self._settled(api, budget, r)

    def _peek(self, api: str, op: str, args: Any) -> Any:
        """One-element op, no waiting: `(found, value)`."""
        r = self._page._locate(self._request(op, args))
        if r.get("k") == "strict":
            raise self._strict_error(api, r)
        if r.get("k") == "none":
            return False, None
        return True, r.get("v")

    def _many(self, op: str, args: Any, func: Optional[str] = None) -> Any:
        """An op over all current matches."""
        req = self._request(op, args)
        req.many = True
        return self._page._locate(req, func=func).get("v")

    # --- actions ------------------------------------------------------

    def click(
        self,
        button: Optional[str] = None,
        click_count: Optional[int] = None,
        delay: Optional[float] = None,
        force: Optional[bool] = None,
        modifiers: Optional[Sequence[str]] = None,
        no_wait_after: Optional[bool] = None,
        position: Optional[Dict[str, float]] = None,
        timeout: Optional[float] = None,
        trial: Optional[bool] = None,
    ) -> None:
        """Click the element with trusted native input: vibesurfer waits
        for it, clicks, lets focus settle, and clicks again if a re-render
        swallowed the click."""
        del delay, no_wait_after
        point = {"position": None if position is None else {"x": position["x"], "y": position["y"]}, "force": bool(force)}
        budget = self._timeout(timeout)
        if trial:
            self._wait_one("locator.click", "clickPoint", point, timeout)
            return
        click: Dict[str, Any] = {"mode": self._page._input_mode}
        if button in ("right", "middle"):
            click["button"] = button
        if click_count is not None and click_count > 1:
            click["count"] = min(click_count, 3)
        if modifiers:
            click["modifiers"] = ",".join(_modifier_wire(m) for m in modifiers)
        req = self._request("clickPoint", point)
        try:
            r = self._page._locate_waiting(req, budget, click=click)
        except errors.Error as e:
            # A popup's own Close button: the click closed the page under it.
            if self._page._closed_by_itself(e):
                return
            raise
        self._settled("locator.click", budget, r)

    def dblclick(self, **kw: Any) -> None:
        kw["click_count"] = 2
        self.click(**kw)

    def tap(self, **kw: Any) -> None:
        """A tap: a click with trusted input (touch contexts see it as one)."""
        self.click(**kw)

    def hover(self, force: Optional[bool] = None, modifiers: Any = None, position: Any = None, timeout: Optional[float] = None, trial: Optional[bool] = None, **_: Any) -> None:
        """Move the pointer over the element with trusted input."""
        pt = self._wait_one("locator.hover", "clickPoint", {"enabled": False}, timeout)
        if trial:
            return
        pt = pt if isinstance(pt, dict) else {}
        self._page._mouse._move_now(float(pt.get("x") or 0.0), float(pt.get("y") or 0.0))

    def fill(self, value: str, force: Optional[bool] = None, no_wait_after: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """Replace the field's value (inputs, textareas, contenteditable)."""
        self._wait_one("locator.fill", "fill", {"value": value}, timeout)

    def clear(self, **kw: Any) -> None:
        self.fill("", **kw)

    def press_sequentially(self, text: str, delay: Optional[float] = None, no_wait_after: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """Focus the element, then type with trusted per-character key
        events, for editors that ignore `fill`."""
        self._wait_one("locator.pressSequentially", "focus", {}, timeout)
        self._page._keyboard.type(text)

    type = press_sequentially

    def press(self, key: str, delay: Optional[float] = None, no_wait_after: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """Focus the element and press a key or chord: `Enter`, `Control+A`."""
        self._wait_one("locator.press", "press", {"key": key}, timeout)

    def focus(self, timeout: Optional[float] = None) -> None:
        self._wait_one("locator.focus", "focus", {}, timeout)

    def blur(self, timeout: Optional[float] = None) -> None:
        self._wait_one("locator.blur", "blur", {}, timeout)

    def set_checked(self, checked: bool, force: Optional[bool] = None, position: Any = None, timeout: Optional[float] = None, trial: Optional[bool] = None, **_: Any) -> None:
        """Check or uncheck a checkbox or radio by clicking it."""
        state = self._wait_one("locator.setChecked", "checked", {}, timeout)
        if state is checked or trial:
            return
        self.click(timeout=timeout, force=force)
        # The click's events may still be on their way to the page
        # (WebKitGTK sends each once the last is acknowledged), so give
        # the state a moment to change before calling the click a failure.
        deadline = time.monotonic() + 1.0
        while True:
            found, v = self._peek("locator.setChecked", "checked", {})
            if not found or v is checked:
                return
            if time.monotonic() >= deadline:
                raise errors.Error("Clicking the checkbox did not change its state", errors.PAGE)
            time.sleep(0.01)

    def check(self, **kw: Any) -> None:
        self.set_checked(True, **kw)

    def uncheck(self, **kw: Any) -> None:
        self.set_checked(False, **kw)

    def select_option(
        self,
        value: Union[str, Sequence[str], None] = None,
        index: Union[int, Sequence[int], None] = None,
        label: Union[str, Sequence[str], None] = None,
        element: Any = None,
        force: Optional[bool] = None,
        no_wait_after: Optional[bool] = None,
        timeout: Optional[float] = None,
    ) -> List[str]:
        """Select options: `value` strings match an option's value or label,
        `label` its label, `index` its position. Returns the selected
        values. Nothing to select deselects all."""
        wanted: List[Dict[str, Any]] = []

        def many(v: Any) -> List[Any]:
            if v is None:
                return []
            return [v] if isinstance(v, (str, int, dict)) else list(v)

        for v in many(value):
            wanted.append(dict(v) if isinstance(v, dict) else {"valueOrLabel": v})
        for v in many(label):
            wanted.append({"label": v})
        for v in many(index):
            wanted.append({"index": v})
        r = self._wait_one("locator.selectOption", "selectOption", {"values": wanted}, timeout)
        vals = r.get("values") if isinstance(r, dict) else None
        return list(vals) if isinstance(vals, list) else []

    def set_input_files(self, files: Any, no_wait_after: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """Set the files of an `<input type=file>`: paths, or
        `{"name", "mimeType", "buffer"}` dicts. An empty list clears them."""
        payload = [
            {"name": f["name"], "mimeType": f["mimeType"], "b64": base64.b64encode(f["bytes"]).decode("ascii")}
            for f in _files_payload(files, "locator.setInputFiles")
        ]
        self._wait_one("locator.setInputFiles", "setFiles", {"files": payload}, timeout)

    def select_text(self, force: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """Select the element's text (inputs and contenteditable)."""
        self._wait_one("locator.selectText", "selectText", {}, timeout)

    def dispatch_event(self, type: str, event_init: Optional[Dict[str, Any]] = None, timeout: Optional[float] = None) -> None:
        """Fire a DOM event on the element, e.g. `click` or `input`."""
        self._wait_one("locator.dispatchEvent", "dispatch", {"type": type, "init": event_init}, timeout)

    def scroll_into_view_if_needed(self, timeout: Optional[float] = None) -> None:
        self._wait_one("locator.scrollIntoViewIfNeeded", "scroll", {}, timeout)

    def drag_to(self, target: "Locator", **_: Any) -> None:
        """Drag this element onto `target` with trusted pointer input."""
        a = self.bounding_box()
        if a is None:
            raise errors.TimeoutError(f"locator.dragTo: {self} is not rendered")
        b = target.bounding_box()
        if b is None:
            raise errors.TimeoutError(f"locator.dragTo: {target} is not rendered")
        self._page._mouse._drag(
            (a["x"] + a["width"] / 2.0, a["y"] + a["height"] / 2.0),
            (b["x"] + b["width"] / 2.0, b["y"] + b["height"] / 2.0),
        )

    def wait_for(self, state: Optional[str] = None, timeout: Optional[float] = None) -> None:
        """Wait until the matches are `attached`, `detached`, `visible` (default) or `hidden`."""
        state = state or "visible"
        budget = self._timeout(timeout)
        req = self._request("waitState", {"state": state})
        req.many = True
        r = self._page._locate_waiting(req, budget)
        if r.get("k") == "strict":
            raise self._strict_error("locator.waitFor", r)
        if r.get("k") == "ok":
            return
        raise errors.TimeoutError(f"locator.waitFor: Timeout {int(budget)}ms exceeded.\nCall log:\n  - waiting for {self} to be {state}")

    def highlight(self) -> None:
        """Outline the matches for a moment (a debugging aid)."""
        self.evaluate_all("(els) => els.forEach((e) => { e.style.outline = '2px solid #f0f'; setTimeout(() => (e.style.outline = ''), 1000); })")

    # --- reading ------------------------------------------------------

    def text_content(self, timeout: Optional[float] = None) -> Optional[str]:
        return self._wait_one("locator.textContent", "text", {}, timeout)

    def inner_text(self, timeout: Optional[float] = None) -> str:
        return self._wait_one("locator.innerText", "innerText", {}, timeout)

    def inner_html(self, timeout: Optional[float] = None) -> str:
        return self._wait_one("locator.innerHTML", "innerHTML", {}, timeout)

    def get_attribute(self, name: str, timeout: Optional[float] = None) -> Optional[str]:
        return self._wait_one("locator.getAttribute", "attr", {"name": name}, timeout)

    def input_value(self, timeout: Optional[float] = None) -> str:
        return self._wait_one("locator.inputValue", "value", {}, timeout)

    def is_checked(self, timeout: Optional[float] = None) -> bool:
        return bool(self._wait_one("locator.isChecked", "checked", {}, timeout))

    def is_disabled(self, timeout: Optional[float] = None) -> bool:
        return bool(self._wait_one("locator.isDisabled", "disabled", {}, timeout))

    def is_enabled(self, timeout: Optional[float] = None) -> bool:
        return not self.is_disabled(timeout)

    def is_editable(self, timeout: Optional[float] = None) -> bool:
        return bool(self._wait_one("locator.isEditable", "editable", {}, timeout))

    def is_focused(self, timeout: Optional[float] = None) -> bool:
        return bool(self._wait_one("locator.isFocused", "focused", {}, timeout))

    def is_visible(self, timeout: Optional[float] = None) -> bool:
        """Whether the element is visible right now (no waiting)."""
        found, v = self._peek("locator.isVisible", "visible", {})
        return found and v is True

    def is_hidden(self, timeout: Optional[float] = None) -> bool:
        return not self.is_visible()

    def count(self) -> int:
        """The number of current matches (no waiting)."""
        req = self._request("count", {})
        req.many = True
        try:
            r = self._page._locate(req)
        except errors.Error as e:
            # A navigation under the query: nothing matched in that document.
            if e.kind == errors.CONTEXT_DESTROYED:
                return 0
            raise
        return int(r.get("n") or 0)

    def all(self) -> List["Locator"]:
        """One locator per current match, in document order (no waiting)."""
        return [self.nth(i) for i in range(self.count())]

    def all_text_contents(self) -> List[str]:
        v = self._many("texts", {})
        return list(v) if isinstance(v, list) else []

    def all_inner_texts(self) -> List[str]:
        v = self._many("innerTexts", {})
        return list(v) if isinstance(v, list) else []

    def bounding_box(self, timeout: Optional[float] = None) -> Optional[Dict[str, float]]:
        """The element's box (`x`, `y`, `width`, `height` in CSS px), or None when it is not rendered."""
        return self._wait_one("locator.boundingBox", "box", {}, timeout)

    def evaluate(self, expression: str, arg: Any = None, timeout: Optional[float] = None) -> Any:
        """Call `expression(element, arg)` in the page and return its result."""
        return self._wait_one("locator.evaluate", "eval", {"arg": _enc(arg, "locator.evaluate")}, timeout, func=expression)

    def evaluate_all(self, expression: str, arg: Any = None) -> Any:
        """Call `expression(elements, arg)` with every match and return its result."""
        return self._many("evalAll", {"arg": _enc(arg, "locator.evaluateAll")}, func=expression)

    def screenshot(self, path: Optional[str] = None, timeout: Optional[float] = None, **_: Any) -> bytes:
        """A PNG of the element, scrolled into view first."""
        self.scroll_into_view_if_needed(timeout)
        b = self.bounding_box(timeout)
        if b is None:
            raise errors.TimeoutError(f"locator.screenshot: {self} is not rendered")
        data = self._page._capture(False, b)
        if path is not None:
            from ._page import _write

            _write(path, data)
        return data

    def aria_snapshot(self, timeout: Optional[float] = None) -> str:
        """The element's accessibility subtree as template text, ready to
        paste into `to_match_aria_snapshot` and trim."""
        from ._aria import aria

        got = aria(self._page, self, None, 0)
        if not got["found"]:
            raise errors.TimeoutError(f"locator.ariaSnapshot: {self} not found")
        return got["text"]

    def normalize(self) -> "Locator":
        """The most readable locator that finds the same single element: by
        test id, then by role and name, then by text; this one otherwise."""
        page = self._page

        def unique(loc: Locator) -> bool:
            try:
                return loc.count() == 1
            except errors.Error:
                return False

        try:
            tid = self.get_attribute(page._test_id_attribute)
        except errors.Error:
            tid = None
        if tid:
            loc = page.get_by_test_id(tid)
            if unique(loc):
                return loc
        try:
            role = self._wait_one("locator.normalize", "role", {})
            name = self._wait_one("locator.normalize", "name", {})
        except errors.Error:
            role, name = "", ""
        if role and name and role != "text":
            loc = page.get_by_role(role, name=name, exact=True)
            if unique(loc):
                return loc
        try:
            text = (self.text_content() or "").strip()
        except errors.Error:
            text = ""
        if text:
            loc = page.get_by_text(text, exact=True)
            if unique(loc):
                return loc
        return self

    def drop(self, files: Any = None, data: Optional[Dict[str, str]] = None) -> None:
        """Drop files and strings on the element as a native drag from
        another application: `data` maps a MIME type to a string."""
        b = self.bounding_box()
        if b is None:
            raise errors.TimeoutError(f"locator.drop: {self} is not rendered")
        x, y = b["x"] + b["width"] / 2.0, b["y"] + b["height"] / 2.0
        tmp: Optional[str] = None
        paths: List[str] = []
        try:
            for f in _files_payload(files, "locator.drop"):
                if f["path"] is not None:
                    paths.append(f["path"])
                    continue
                if tmp is None:
                    tmp = tempfile.mkdtemp(prefix="testsurfer-drop-")
                p = os.path.join(tmp, f["name"])
                with open(p, "wb") as fh:
                    fh.write(f["bytes"])
                paths.append(p)
            from ._serialize import dumps

            payload = dumps({"files": paths, "data": [[k, v] for k, v in (data or {}).items()]})
            pg = self._page
            pid = pg._ensure_open()
            req = (
                Request("vs_drop")
                .arg(pid)
                .arg(fmt_coord(x))
                .arg(fmt_coord(y))
                .arg(base64.b64encode(payload.encode("utf-8")).decode("ascii"))
                .flag("session", pg._session_id)
            )
            got = pg._wire.call(req)
        finally:
            if tmp is not None:
                import shutil

                shutil.rmtree(tmp, ignore_errors=True)
        if not got.body or got.body[0] != "accepted":
            raise errors.usage("locator.drop: the page did not accept the drop")


def _enc(arg: Any, what: str) -> Any:
    try:
        return encode(arg)
    except TypeError as e:
        raise errors.usage(f"{what}: {e}") from None


class FrameLocator:
    """Locators inside the document of the iframe a locator matches
    (Playwright's `FrameLocator`)."""

    def __init__(self, frame: Locator) -> None:
        self._frame = frame

    def __repr__(self) -> str:
        return f"<FrameLocator {self._frame}>"

    @property
    def owner(self) -> Locator:
        """The `<iframe>` locator itself."""
        return self._frame

    def _inside(self) -> Locator:
        return self._frame._content()

    @property
    def first(self) -> "FrameLocator":
        return FrameLocator(self._frame.first)

    @property
    def last(self) -> "FrameLocator":
        return FrameLocator(self._frame.last)

    def nth(self, index: int) -> "FrameLocator":
        return FrameLocator(self._frame.nth(index))

    def locator(self, selector_or_locator: Union[str, Locator], **kw: Any) -> Locator:
        return self._inside().locator(selector_or_locator, **kw)

    def frame_locator(self, selector: str) -> "FrameLocator":
        """An iframe inside this one."""
        return FrameLocator(self._inside().locator(selector))

    def get_by_role(self, role: str, **kw: Any) -> Locator:
        return self._inside().get_by_role(role, **kw)

    def get_by_text(self, text: TextLike, exact: Optional[bool] = None) -> Locator:
        return self._inside().get_by_text(text, exact)

    def get_by_label(self, text: TextLike, exact: Optional[bool] = None) -> Locator:
        return self._inside().get_by_label(text, exact)

    def get_by_placeholder(self, text: TextLike, exact: Optional[bool] = None) -> Locator:
        return self._inside().get_by_placeholder(text, exact)

    def get_by_alt_text(self, text: TextLike, exact: Optional[bool] = None) -> Locator:
        return self._inside().get_by_alt_text(text, exact)

    def get_by_title(self, text: TextLike, exact: Optional[bool] = None) -> Locator:
        return self._inside().get_by_title(text, exact)

    def get_by_test_id(self, test_id: TextLike) -> Locator:
        return self._inside().get_by_test_id(test_id)
