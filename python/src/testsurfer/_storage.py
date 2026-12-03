"""Storage: a context's storage state (cookies and each origin's
localStorage), persistent contexts kept in a directory, and a page's
localStorage and sessionStorage."""

from __future__ import annotations

import json
import os
from typing import TYPE_CHECKING, Any, Dict, List, Optional, Union

from . import _errors as errors

if TYPE_CHECKING:
    from ._browser import Browser
    from ._context import BrowserContext
    from ._page import Page

StorageState = Dict[str, Any]

READ_ORIGIN = """() => {
  const o = location.origin;
  if (!o || o === 'null') return null;
  const items = [];
  for (let i = 0; i < localStorage.length; i++) {
    const k = localStorage.key(i);
    if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });
  }
  return { origin: o, localStorage: items };
}"""


def load(path: Union[str, "os.PathLike[str]"]) -> StorageState:
    """Read a state saved with `storage_state(path=...)`."""
    try:
        with open(path, encoding="utf-8") as f:
            return json.load(f)
    except (OSError, ValueError) as e:
        raise errors.usage(f"storageState {os.fspath(path)}: {e}") from None


def save(state: StorageState, path: Union[str, "os.PathLike[str]"]) -> None:
    p = os.fspath(path)
    d = os.path.dirname(os.path.abspath(p))
    try:
        os.makedirs(d, exist_ok=True)
        with open(p, "w", encoding="utf-8") as f:
            json.dump(state, f, indent=2)
    except OSError as e:
        raise errors.usage(f"storageState {p}: {e}") from None


def storage_state(ctx: "BrowserContext", path: Optional[Union[str, "os.PathLike[str]"]] = None) -> StorageState:
    """The context's cookies and the localStorage of its pages' origins."""
    cookies = ctx.cookies()
    origins: List[Dict[str, Any]] = []
    for p in ctx.pages:
        if p._page_id is None:
            continue
        try:
            o = p.evaluate(READ_ORIGIN)
        except errors.Error:
            continue
        if o and o.get("localStorage") and not any(x["origin"] == o["origin"] for x in origins):
            origins.append({"origin": o["origin"], "localStorage": o["localStorage"]})
    state = {"cookies": cookies, "origins": origins}
    if path is not None:
        save(state, path)
    return state


def apply_storage_state(ctx: "BrowserContext", state: StorageState) -> None:
    """Put `state`'s cookies in the jar and its localStorage in each origin."""
    cookies = state.get("cookies") or []
    if cookies:
        ctx.add_cookies(cookies)
    origins = [o for o in (state.get("origins") or []) if o.get("localStorage")]
    if not origins:
        return
    # A page at each origin, its document made up by a route, sets the items.
    page = ctx.new_page()
    for o in origins:
        url = f"{o['origin']}/__testsurfer_storage_state__"
        page.route(url, lambda r: r.fulfill(body="<!doctype html><title>storage</title>", content_type="text/html"))
        page.goto(url)
        page.evaluate("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", o["localStorage"])
        page.unroute_all()
    page.close()


class PersistentContext:
    """A context whose cookies and localStorage live in a directory: loaded
    on launch, written back on `close`, so a later launch with the same
    directory starts where this one ended. Session cookies end with it.
    Everything a `BrowserContext` does, it does."""

    def __init__(self, browser: "Browser", context: "BrowserContext", file: str) -> None:
        self._browser = browser
        self._context = context
        self._file = file

    def __getattr__(self, name: str) -> Any:
        return getattr(self._context, name)

    def __enter__(self) -> "PersistentContext":
        return self

    def __exit__(self, *exc: Any) -> None:
        self.close()

    @property
    def context(self) -> "BrowserContext":
        return self._context

    def close(self, reason: Optional[str] = None) -> None:
        """Save the state to the directory, then close the context and the browser."""
        try:
            state = self._context.storage_state()
        except errors.Error:
            state = None
        if state is not None:
            state["cookies"] = [c for c in state["cookies"] if c.get("expires", -1) > 0]
            save(state, self._file)
        self._context.close()
        self._browser.close()


class WebStorage:
    """A page's localStorage or sessionStorage, for its current origin."""

    def __init__(self, page: "Page", area: str) -> None:
        self._page = page
        self._area = area

    def _call(self, body: str, arg: Any = None) -> Any:
        return self._page.evaluate(f"(a) => {{ const s = window.{self._area}; {body} }}", arg)

    def get_item(self, name: str) -> Optional[str]:
        return self._call("return s.getItem(a);", name)

    def set_item(self, name: str, value: str) -> None:
        self._call("s.setItem(a[0], a[1]); return null;", [name, value])

    def remove_item(self, name: str) -> None:
        self._call("s.removeItem(a); return null;", name)

    def clear(self) -> None:
        self._call("s.clear(); return null;")

    def items(self) -> List[Dict[str, str]]:
        """Every item as `{"name", "value"}`, in key order."""
        return self._call(
            "const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;"
        )
