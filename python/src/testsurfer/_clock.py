"""Playwright's Clock: fake time in the page, done by the daemon (`vs_clock`)."""

from __future__ import annotations

import base64
import datetime as _dt
import re
from typing import TYPE_CHECKING, Any, Optional, Union

from . import _errors as errors
from ._serialize import dumps
from ._wire import Request

if TYPE_CHECKING:
    from ._context import BrowserContext
    from ._page import Page

TimeLike = Union[int, float, str, _dt.datetime]


def iso_millis(s: str) -> Optional[int]:
    """`2024-02-02T08:00:00Z` (or with an offset or fraction) as Unix milliseconds."""
    m = re.fullmatch(
        r"(\d{4,})-(\d{1,2})-(\d{1,2})(?:[T ](\d{1,2})(?::(\d{1,2}))?(?::(\d{1,2}(?:\.\d+)?))?)?\s*(Z|[+-]\d{1,2}(?::?\d{2})?)?",
        s.strip(),
    )
    if m is None:
        return None
    year, month, day = int(m.group(1)), int(m.group(2)), int(m.group(3))
    hour = int(m.group(4) or 0)
    minute = int(m.group(5) or 0)
    sec = float(m.group(6) or 0)
    offset_min = 0
    tz = m.group(7)
    if tz and tz != "Z":
        sign = -1 if tz[0] == "-" else 1
        digits = tz[1:].replace(":", "")
        hh = int(digits[:2]) if len(digits) >= 2 else int(digits)
        mm = int(digits[2:4]) if len(digits) >= 4 else 0
        offset_min = sign * (hh * 60 + mm)
    try:
        days = (_dt.date(year, month, day) - _dt.date(1970, 1, 1)).days
    except ValueError:
        return None
    return ((days * 24 + hour) * 60 + minute - offset_min) * 60_000 + round(sec * 1000)


def to_millis(t: TimeLike) -> int:
    """A point in time: Unix milliseconds, a `datetime`, or an ISO 8601 string."""
    if isinstance(t, bool):
        raise errors.usage(f"clock: not a time: {t!r}")
    if isinstance(t, (int, float)):
        return int(t)
    if isinstance(t, _dt.datetime):
        if t.tzinfo is None:
            t = t.replace(tzinfo=_dt.timezone.utc)
        return int(round(t.timestamp() * 1000))
    ms = iso_millis(str(t))
    if ms is None:
        raise errors.usage(f"clock: not a time: {t!r}")
    return ms


def span_ms(t: Union[int, float, str]) -> int:
    """A span: milliseconds, or `"01:00"` / `"02:34:10"`."""
    if isinstance(t, (int, float)):
        return int(t)
    ms = 0
    for p in str(t).split(":"):
        try:
            ms = ms * 60 + int(p.strip())
        except ValueError:
            raise errors.usage(f"clock: not a duration: {t!r}") from None
    return ms * 1000


class Clock:
    """Fake time for a page or every page of a context."""

    def __init__(self, page: Optional["Page"] = None, context: Optional["BrowserContext"] = None) -> None:
        self._page = page
        self._context = context

    def _run(self, op: Any) -> None:
        arg = base64.b64encode(dumps(op).encode("utf-8")).decode("ascii")
        if self._page is not None:
            p = self._page
            pid = p._ensure_open()
            p._wire.call(Request("vs_clock").arg(arg).flag("session", p._session_id).flag("page", pid))
        else:
            c = self._context
            assert c is not None
            c._browser._wire.call(Request("vs_clock").arg(arg).flag("session", c._session_id))

    def install(self, time: Optional[TimeLike] = None) -> None:
        """Fake Date, timers, animation frames and performance.now, from `time` (now by default)."""
        op: Any = {"kind": "install"}
        if time is not None:
            op["time"] = to_millis(time)
        self._run(op)

    def fast_forward(self, ticks: Union[int, float, str]) -> None:
        """Jump ahead by `ticks` (ms, or `"01:00:00"`), firing each due timer at most once."""
        self._run({"kind": "fastForward", "ms": span_ms(ticks)})

    def run_for(self, ticks: Union[int, float, str]) -> None:
        """Advance by `ticks`, firing every timer that comes due on the way."""
        self._run({"kind": "runFor", "ms": span_ms(ticks)})

    def pause_at(self, time: TimeLike) -> None:
        """Advance to `time`, firing timers on the way, and stop the clock there."""
        self._run({"kind": "pauseAt", "time": to_millis(time)})

    def resume(self) -> None:
        """Let a paused clock run again."""
        self._run({"kind": "resume"})

    def set_fixed_time(self, time: TimeLike) -> None:
        """`Date.now()` and `new Date()` always answer `time`; timers run as usual."""
        self._run({"kind": "fixed", "time": to_millis(time)})

    def set_system_time(self, time: TimeLike) -> None:
        """Change the wall-clock time without firing timers."""
        self._run({"kind": "system", "time": to_millis(time)})
