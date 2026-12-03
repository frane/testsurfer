"""Values between Python and the page, in the page engine's tagged form
(vibesurfer `engine/src/serialize.js`): JSON, with `{"$t": tag, "v": ...}`
for what JSON cannot say (undefined, NaN, dates, maps, handles)."""

from __future__ import annotations

import datetime as _dt
import json
import math
import re
from typing import Any


class JsValue:
    """A value already in the page's tagged form (see the `js` module)."""

    __slots__ = ("tagged",)

    def __init__(self, tagged: Any) -> None:
        self.tagged = tagged

    def __repr__(self) -> str:
        return f"JsValue({self.tagged!r})"


def dumps(v: Any) -> str:
    """Compact JSON, as the Rust client writes it."""
    return json.dumps(v, separators=(",", ":"), ensure_ascii=False)


def js_string(s: str) -> str:
    """A string literal for a JavaScript expression."""
    return json.dumps(s, ensure_ascii=False)


def show(v: Any) -> str:
    """A value as JSON text, for messages."""
    return json.dumps(v, separators=(",", ":"), ensure_ascii=False)


def pattern_flags(p: "re.Pattern[str]") -> str:
    out = ""
    if p.flags & re.IGNORECASE:
        out += "i"
    if p.flags & re.MULTILINE:
        out += "m"
    if p.flags & re.DOTALL:
        out += "s"
    return out


def iso_from_datetime(d: _dt.datetime) -> str:
    if d.tzinfo is None:
        d = d.replace(tzinfo=_dt.timezone.utc)
    d = d.astimezone(_dt.timezone.utc)
    return d.strftime("%Y-%m-%dT%H:%M:%S.") + f"{d.microsecond // 1000:03d}Z"


def encode(v: Any) -> Any:
    """Encode an argument for the page."""
    from ._handle import JSHandle  # a cycle: handles encode by reference

    if isinstance(v, JsValue):
        return v.tagged
    if isinstance(v, JSHandle):
        return {"$t": "h", "v": v._id}
    if isinstance(v, bool) or v is None or isinstance(v, (int, str)):
        return v
    if isinstance(v, float):
        if math.isnan(v):
            return {"$t": "n", "v": "NaN"}
        if math.isinf(v):
            return {"$t": "n", "v": "Infinity" if v > 0 else "-Infinity"}
        if v == 0.0 and math.copysign(1.0, v) < 0:
            return {"$t": "n", "v": "-0"}
        return v
    if isinstance(v, _dt.datetime):
        return {"$t": "d", "v": iso_from_datetime(v)}
    if isinstance(v, re.Pattern):
        return {"$t": "r", "v": [v.pattern, pattern_flags(v)]}
    if isinstance(v, dict):
        return {"$t": "o", "v": {str(k): encode(x) for k, x in v.items()}}
    if isinstance(v, (list, tuple)):
        return [encode(x) for x in v]
    if isinstance(v, (set, frozenset)):
        return {"$t": "set", "v": [encode(x) for x in v]}
    raise TypeError(f"argument is not serializable: {v!r}")


def decode(v: Any) -> Any:
    """Decode a value from the page. What JSON cannot hold comes back as
    its nearest JSON form: undefined, NaN and the infinities as None,
    dates as ISO strings, regexes as `/source/flags`, maps as dicts (or
    `[key, value]` pairs when a key is not a string), sets as lists, DOM
    nodes and windows as empty dicts (as Playwright does)."""
    if isinstance(v, list):
        return [decode(x) for x in v]
    if not isinstance(v, dict):
        return v
    tag = v.get("$t")
    inner = v.get("v")
    if not isinstance(tag, str):
        return {k: decode(x) for k, x in v.items()}
    if tag == "u":
        return None
    if tag == "n":
        return -0.0 if inner == "-0" else None
    if tag in ("b", "d", "url"):
        return inner
    if tag == "r":
        src = inner[0] if isinstance(inner, list) and len(inner) > 0 else ""
        flags = inner[1] if isinstance(inner, list) and len(inner) > 1 else ""
        return f"/{src}/{flags}"
    if tag == "e":
        inner = inner or {}
        return {"name": inner.get("name"), "message": inner.get("message")}
    if tag in ("node", "win", "cyc"):
        return {}
    if tag == "map":
        pairs = [(decode(p[0]), decode(p[1])) for p in (inner or []) if isinstance(p, list) and len(p) >= 2]
        if all(isinstance(k, str) for k, _ in pairs):
            return {k: x for k, x in pairs}
        return [[k, x] for k, x in pairs]
    if tag == "set":
        return [decode(x) for x in (inner or [])]
    if tag == "o":
        return {k: decode(x) for k, x in (inner or {}).items()}
    return v
