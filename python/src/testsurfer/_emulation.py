"""Context and media emulation: Playwright's context options, done by the
daemon (`vs_emulate`). The page side runs at each document's start;
headers, credentials, offline and script policy are done by the
session's proxy."""

from __future__ import annotations

import base64
from typing import TYPE_CHECKING, Any, Dict, Optional

from ._serialize import dumps
from ._wire import Request

if TYPE_CHECKING:
    from ._context import BrowserContext
    from ._page import Page


def _media(out: Dict[str, Any], media: Any, color_scheme: Any, reduced_motion: Any, forced_colors: Any, contrast: Any) -> None:
    for k, v in (
        ("media", media),
        ("colorScheme", color_scheme),
        ("reducedMotion", reduced_motion),
        ("forcedColors", forced_colors),
        ("contrast", contrast),
    ):
        if v is not None:
            out[k] = v


def geolocation_json(g: Dict[str, float]) -> Dict[str, float]:
    return {"latitude": g["latitude"], "longitude": g["longitude"], "accuracy": g.get("accuracy") or 0.0}


def credentials_json(c: Dict[str, Any]) -> Dict[str, Any]:
    return {"username": c["username"], "password": c["password"], "origin": c.get("origin")}


def initial(o: Dict[str, Any]) -> Dict[str, Any]:
    """The `vs_emulate` options a new context starts with."""
    m: Dict[str, Any] = {}
    for key, name in (("user_agent", "userAgent"), ("locale", "locale"), ("timezone_id", "timezoneId")):
        if o.get(key) is not None:
            m[name] = o[key]
    if o.get("has_touch") or o.get("is_mobile"):
        m["hasTouch"] = True
    if o.get("is_mobile"):
        m["isMobile"] = True
    if o.get("java_script_enabled") is False:
        m["javaScriptEnabled"] = False
    if o.get("bypass_csp"):
        m["bypassCSP"] = True
    if o.get("geolocation") is not None:
        m["geolocation"] = geolocation_json(o["geolocation"])
    if o.get("permissions"):
        m["permissions"] = list(o["permissions"])
    if o.get("offline"):
        m["offline"] = True
    if o.get("extra_http_headers"):
        m["extraHTTPHeaders"] = {k.lower(): str(v) for k, v in o["extra_http_headers"].items()}
    if o.get("http_credentials") is not None:
        m["httpCredentials"] = credentials_json(o["http_credentials"])
    _media(m, o.get("media"), o.get("color_scheme"), o.get("reduced_motion"), o.get("forced_colors"), o.get("contrast"))
    return m


def emulate(ctx: "BrowserContext", cfg: Dict[str, Any]) -> None:
    if not cfg:
        return
    arg = base64.b64encode(dumps(cfg).encode("utf-8")).decode("ascii")
    ctx._browser._wire.call(Request("vs_emulate").arg(arg).flag("session", ctx._session_id))


def emulate_media(page: "Page", media: Optional[str], color_scheme: Optional[str], reduced_motion: Optional[str], forced_colors: Optional[str], contrast: Optional[str]) -> None:
    cfg: Dict[str, Any] = {}
    _media(cfg, media, color_scheme, reduced_motion, forced_colors, contrast)
    if not cfg:
        return
    pid = page._ensure_open()
    arg = base64.b64encode(dumps(cfg).encode("utf-8")).decode("ascii")
    page._wire.call(Request("vs_emulate").arg(arg).flag("session", page._session_id).flag("page", pid))
