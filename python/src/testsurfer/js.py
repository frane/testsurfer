"""JavaScript values JSON has no form for, as `evaluate` arguments:
`page.evaluate("({ d }) => d.getUTCFullYear()", {"d": js.date("2024-01-01T00:00:00.000Z")})`.

A `datetime`, a compiled `re` pattern and the float values NaN and the
infinities pass as a Date, a RegExp and a number without these helpers.
Results come back as their nearest JSON form: a date as its ISO string,
a BigInt as its decimal string.
"""

from __future__ import annotations

import datetime as _dt
import math
from typing import Union

from ._serialize import JsValue, iso_from_datetime


def undefined() -> JsValue:
    """`undefined`."""
    return JsValue({"$t": "u"})


def date(value: Union[str, _dt.datetime]) -> JsValue:
    """A `Date` from an ISO 8601 string or a `datetime` (naive means UTC)."""
    iso = value if isinstance(value, str) else iso_from_datetime(value)
    return JsValue({"$t": "d", "v": iso})


def date_ms(ms: int) -> JsValue:
    """A `Date` at `ms` milliseconds since the epoch."""
    d = _dt.datetime(1970, 1, 1, tzinfo=_dt.timezone.utc) + _dt.timedelta(milliseconds=ms)
    return JsValue({"$t": "d", "v": iso_from_datetime(d)})


def bigint(digits: Union[str, int]) -> JsValue:
    """A `BigInt` from its decimal digits."""
    return JsValue({"$t": "b", "v": str(digits)})


def regex(source: str, flags: str = "") -> JsValue:
    """A `RegExp`."""
    return JsValue({"$t": "r", "v": [source, flags]})


def number(v: float) -> Union[JsValue, float]:
    """`NaN`, `Infinity` or `-Infinity`; other numbers as they are."""
    if math.isnan(v):
        return JsValue({"$t": "n", "v": "NaN"})
    if math.isinf(v):
        return JsValue({"$t": "n", "v": "Infinity" if v > 0 else "-Infinity"})
    return v
