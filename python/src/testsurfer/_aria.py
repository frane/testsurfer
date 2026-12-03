"""Accessibility snapshots, rendered and matched by the daemon (`vs_aria`)."""

from __future__ import annotations

import base64
from typing import TYPE_CHECKING, Any, Dict, Optional

from ._serialize import dumps
from ._wire import Request

if TYPE_CHECKING:
    from ._locator import Locator
    from ._page import Page


def aria(page: "Page", scope: Optional["Locator"], template: Optional[str], timeout: float) -> Dict[str, Any]:
    """One `vs_aria` call: the page, or the element `scope` finds (strict).
    `timeout` in ms. Returns `found`, `matched` (None without a template) and `text`."""
    pid = page._ensure_open()
    req = Request("vs_aria").arg(pid).flag("session", page._session_id).flag("timeout", int(timeout))
    if scope is not None:
        r = scope._request("refs", {})
        req.flag("locate", dumps({"steps": r.steps, "op": "refs", "args": {}}))
    if template is not None:
        req.flag("expect", base64.b64encode(template.encode("utf-8")).decode("ascii"))
    resp = page._wire.call(req)

    def field(k: str) -> Optional[str]:
        for line in resp.body:
            if line.startswith(k + " "):
                return line[len(k) + 1:]
        return None

    text = ""
    raw = field("text")
    if raw is not None:
        try:
            text = base64.b64decode(raw.strip()).decode("utf-8", "replace")
        except ValueError:
            text = ""
    m = field("match")
    return {"found": field("found") == "1", "matched": None if m is None else m == "1", "text": text}
