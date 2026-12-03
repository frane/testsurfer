"""URLs as a page sees them: relative ones against the base URL, and data: URLs."""

from __future__ import annotations

import urllib.parse
from typing import Optional


def resolve_against(base: Optional[str], url: str) -> str:
    """`url` against the base URL, when there is one and `url` is relative."""
    if base and "://" not in url and not url.startswith("data:") and not url.startswith("about:"):
        return join_url(base, url)
    return url


def join_url(base: str, path: str) -> str:
    """`path` against `base`, as a browser resolves a link."""
    i = base.find("://")
    if i < 0:
        return path
    start = i + 3
    slash = base.find("/", start)
    if slash < 0:
        scheme_host, base_path = base, "/"
    else:
        scheme_host, base_path = base[:slash], base[slash:]
    if path.startswith("/"):
        return scheme_host + path
    if path.startswith("?") or path.startswith("#"):
        cut = base_path.find(path[0])
        if cut < 0:
            cut = len(base_path)
        return scheme_host + base_path[:cut] + path
    d = base_path[: base_path.rfind("/") + 1] if "/" in base_path else ""
    return scheme_host + d + path


def percent_encode(s: str) -> str:
    return urllib.parse.quote(s, safe="-_.!~*'()")


def percent_decode(s: str) -> str:
    try:
        return urllib.parse.unquote(s, errors="strict")
    except UnicodeDecodeError:
        return s
