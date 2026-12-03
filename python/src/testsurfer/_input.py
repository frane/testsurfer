"""Keyboard and mouse at page level, as Playwright's `page.keyboard` and
`page.mouse`. Pointer input is native and trusted (vibesurfer's cursor
primitives); keys go to the focused element."""

from __future__ import annotations

import time
from typing import TYPE_CHECKING, Optional, Tuple

from . import _errors as errors
from ._page import fmt_coord, fmt_num
from ._serialize import js_string
from ._wire import Request

if TYPE_CHECKING:
    from ._page import Page


class Keyboard:
    """The keyboard of a page."""

    def __init__(self, page: "Page") -> None:
        self._page = page

    def press(self, key: str, delay: Optional[float] = None) -> None:
        """Press a key or chord on the focused element: `Enter`, `Shift+Tab`, `ControlOrMeta+a`."""
        self._page._engine_call(f"E.key({js_string(key)})")

    def down(self, key: str) -> None:
        self._page._engine_call(f"E.key({js_string(key)},'down')")

    def up(self, key: str) -> None:
        self._page._engine_call(f"E.key({js_string(key)},'up')")

    def type(self, text: str, delay: Optional[float] = None) -> None:
        """Type `text` with trusted per-character key events."""
        p = self._page
        pid = p._ensure_open()
        p._wire.call(Request("vs_type").arg(pid).arg(text).flag("session", p._session_id).flag("mode", p._input_mode))

    def insert_text(self, text: str) -> None:
        """Insert `text` as an input event, without key events."""
        self._page._engine_call(f"E.insertText({js_string(text)})")


class Mouse:
    """The mouse of a page. Coordinates are CSS pixels in the viewport."""

    def __init__(self, page: "Page") -> None:
        self._page = page

    def _move_now(self, x: float, y: float) -> None:
        p = self._page
        pid = p._ensure_open()
        req = (
            Request("vs_move_to")
            .arg(pid)
            .arg(fmt_coord(x))
            .arg(fmt_coord(y))
            .flag("css")
            .flag("session", p._session_id)
            .flag("mode", p._input_mode)
        )
        p._wire.call(req)

    def _drag(self, frm: Tuple[float, float], to: Tuple[float, float]) -> None:
        """Press at `frm`, move along a path, release at `to`."""
        p = self._page
        pid = p._ensure_open()
        req = (
            Request("vs_drag")
            .arg(pid)
            .arg(fmt_coord(frm[0]))
            .arg(fmt_coord(frm[1]))
            .arg(fmt_coord(to[0]))
            .arg(fmt_coord(to[1]))
            .flag("css")
            .flag("session", p._session_id)
            .flag("token", p._token or "0")
            .flag("mode", p._input_mode)
        )
        resp = p._wire.call(req)
        p._set_token(resp.token)

    def _click_at(self, x: float, y: float, button: Optional[str], count: int) -> None:
        """A trusted native click at (x, y) in CSS pixels."""
        p = self._page
        pid = p._ensure_open()
        req = (
            Request("vs_click_at")
            .arg(pid)
            .arg(fmt_coord(x))
            .arg(fmt_coord(y))
            .flag("css")
            .flag("session", p._session_id)
            .flag("token", p._token or "0")
            .flag("mode", p._input_mode)
        )
        if button in ("right", "middle"):
            req.flag("button", button)
        if count > 1:
            req.flag("count", min(count, 3))
        resp = p._wire.call(req)
        p._set_token(resp.token)

    def move(self, x: float, y: float, steps: Optional[int] = None) -> None:
        """Move the pointer. While a button is down, the move is part of the
        drag `up` makes; `steps` has no effect (vibesurfer draws a path)."""
        st = self._page._pointer
        st["at"] = (x, y)
        if st["pressed_at"] is not None:
            return
        self._move_now(x, y)

    def click(self, x: float, y: float, button: Optional[str] = None, click_count: Optional[int] = None, delay: Optional[float] = None) -> None:
        """Click at (x, y)."""
        self._page._pointer["at"] = (x, y)
        self._click_at(x, y, button, click_count or 1)

    def dblclick(self, x: float, y: float, button: Optional[str] = None, delay: Optional[float] = None) -> None:
        self.click(x, y, button, 2)

    def down(self, button: Optional[str] = None, click_count: Optional[int] = None) -> None:
        """Press the button where the pointer is."""
        st = self._page._pointer
        st["pressed_at"] = st["at"]

    def up(self, button: Optional[str] = None, click_count: Optional[int] = None) -> None:
        """Release it: a click where it was pressed, or a drag to where the pointer is now."""
        st = self._page._pointer
        frm, at = st["pressed_at"], st["at"]
        st["pressed_at"] = None
        if frm is None:
            return
        if frm == at:
            self._click_at(at[0], at[1], None, 1)
        else:
            self._drag(frm, at)

    def wheel(self, delta_x: float, delta_y: float) -> None:
        """Scroll by (delta_x, delta_y) where the pointer is, with native wheel input."""
        p = self._page
        x, y = p._pointer["at"]
        pid = p._ensure_open()
        # A wheel sent before the page has drawn a frame since its load is
        # dropped by WebKit (no wheel event, no scroll); wait for one.
        self._next_frames()
        req = (
            Request("vs_wheel")
            .arg(pid)
            .arg(fmt_num(x))
            .arg(fmt_num(y))
            .arg(fmt_num(delta_x))
            .arg(fmt_num(delta_y))
            .flag("css")
            .flag("session", p._session_id)
            .flag("mode", p._input_mode)
        )
        p._wire.call(req)
        # Let the page see the scroll before the next call reads it.
        self._next_frames()
        time.sleep(0)

    def _next_frames(self) -> None:
        """Return once the page has drawn two more frames."""
        try:
            self._page.evaluate("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))")
        except errors.Error:
            pass
