"""JSHandle: a value that stays in the page, held by the test."""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from . import _errors as errors
from ._serialize import dumps, encode, js_string

if TYPE_CHECKING:
    from ._page import Page


class JSHandle:
    """A page value held by the test (Playwright's `JSHandle`). Pass it as
    an `evaluate` argument, or inside one, to hand the value back in."""

    def __init__(self, page: "Page", id: int, preview: str) -> None:
        self._page = page
        self._id = id
        self._preview = preview

    def __repr__(self) -> str:
        return f"JSHandle@{self._preview}"

    @classmethod
    def _adopt(cls, page: "Page", expr: str) -> "JSHandle":
        """The handle the expression's value (awaited) gets."""
        v = page._engine_call(f"E.adoptValue({expr})")
        if not isinstance(v, dict) or not isinstance(v.get("id"), int):
            raise errors.usage(f"evaluateHandle: unexpected reply {v!r}")
        return cls(page, v["id"], v.get("p") or "")

    def _call(self, expression: str, arg: Any) -> str:
        try:
            a = dumps(encode(arg))
        except TypeError as e:
            raise errors.usage(f"jsHandle.evaluate: {e}") from None
        return f"({expression})(E.h({self._id}),E.des({a}))"

    def evaluate(self, expression: str, arg: Any = None) -> Any:
        """Call `expression(value, arg)` in the page and return its result."""
        return self._page._engine_call(self._call(expression, arg))

    def evaluate_handle(self, expression: str, arg: Any = None) -> "JSHandle":
        """Like `evaluate`, keeping the result in the page."""
        return JSHandle._adopt(self._page, self._call(expression, arg))

    def json_value(self) -> Any:
        """The value, serialized back."""
        return self._page._engine_call(f"E.h({self._id})")

    def get_property(self, property_name: str) -> "JSHandle":
        """A handle to one property of the value."""
        return JSHandle._adopt(self._page, f"(function(v){{return v==null?undefined:v[{js_string(property_name)}];}})(E.h({self._id}))")

    def dispose(self) -> None:
        """Let the page forget the value."""
        try:
            self._page._engine_call(f"E.drop({self._id})")
        except errors.Error:
            pass
