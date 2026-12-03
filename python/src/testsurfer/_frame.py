"""Frames: one frame of a page's frame tree, the main frame or an iframe."""

from __future__ import annotations

from typing import TYPE_CHECKING, Any, List, Optional

from . import _errors as errors
from ._query import Chain, Query, Step
from ._serialize import dumps, encode, js_string

if TYPE_CHECKING:
    from ._locator import Locator
    from ._page import Page


class Frame:
    """One frame of a page: the main frame or an iframe."""

    def __init__(
        self,
        page: "Page",
        element: Optional[int],
        parent: Optional[int],
        name: str,
        url: str,
        cross_origin: bool,
        siblings: Optional[List["Frame"]] = None,
    ) -> None:
        self._page = page
        # The iframe element's handle; None for the main frame.
        self._element = element
        self._parent = parent
        self._name = name
        self._url = url
        self._cross_origin = cross_origin
        self._siblings = siblings

    def __repr__(self) -> str:
        return f"<Frame url={self._url!r}>"

    @property
    def url(self) -> str:
        return self._url

    @property
    def name(self) -> str:
        return self._name

    @property
    def page(self) -> "Page":
        return self._page

    def is_main(self) -> bool:
        return self._element is None

    @property
    def parent_frame(self) -> Optional["Frame"]:
        """The frame this one sits in, from the listing it came from."""
        if self._element is None:
            return None
        frames = self._siblings if self._siblings is not None else self._page.frames
        for f in frames:
            if self._parent is None and f._element is None:
                return f
            if self._parent is not None and f._element == self._parent:
                return f
        return None

    @property
    def child_frames(self) -> List["Frame"]:
        frames = self._siblings if self._siblings is not None else self._page.frames
        return [f for f in frames if f.parent_frame is not None and f.parent_frame._element == self._element]

    def locator(self, selector: str, **kw: Any) -> "Locator":
        """Locators in this frame."""
        from ._locator import Locator

        if self._element is None:
            return self._page.locator(selector, **kw)
        base = Locator(self._page, Chain([Step(Query("handle", id=self._element)), Step(Query("frame"))]))
        return base.locator(selector, **kw)

    def get_by_role(self, role: str, **kw: Any) -> "Locator":
        return self.locator(":root").get_by_role(role, **kw) if self._element is not None else self._page.get_by_role(role, **kw)

    def get_by_text(self, text: Any, exact: Optional[bool] = None) -> "Locator":
        return self.locator(":root").get_by_text(text, exact) if self._element is not None else self._page.get_by_text(text, exact)

    def evaluate(self, expression: str, arg: Any = None) -> Any:
        """Run `expression` (or a function source called with `arg`) in this frame."""
        if self._element is None:
            return self._page.evaluate(expression, arg)
        try:
            a = dumps(encode(arg))
        except TypeError as e:
            raise errors.usage(f"frame.evaluate: {e}") from None
        if self._cross_origin:
            body = f"(function(){{var v=({expression});return typeof v==='function'?v(E.des({a})):v;}})()"
            return self._page._engine_call(body, self._url)
        src = js_string(f"({expression})")
        body = f"(function(){{var w=E.h({self._element}).contentWindow;var v=w.eval({src});return typeof v==='function'?v(E.des({a})):v;}})()"
        return self._page._engine_call(body)

    def content(self) -> str:
        return self.evaluate("(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()")

    def title(self) -> str:
        return self.evaluate("document.title")
