"""Playwright's selector-taking page calls (`page.click(selector)`, ...),
each the same call on `page.locator(selector)`, and `$eval` / `$$eval`."""

from __future__ import annotations

from typing import Any, Dict, List, Optional

from . import _errors as errors
from ._serialize import encode


class PageSelectors:
    """Mixed into `Page`, which supplies `locator`."""

    locator: Any

    def click(self, selector: str, **kw: Any) -> None:
        self.locator(selector).click(**kw)

    def dblclick(self, selector: str, **kw: Any) -> None:
        self.locator(selector).dblclick(**kw)

    def fill(self, selector: str, value: str, **kw: Any) -> None:
        self.locator(selector).fill(value, **kw)

    def press(self, selector: str, key: str, **kw: Any) -> None:
        self.locator(selector).press(key, **kw)

    def type(self, selector: str, text: str, **kw: Any) -> None:
        self.locator(selector).press_sequentially(text, **kw)

    def check(self, selector: str, **kw: Any) -> None:
        self.locator(selector).check(**kw)

    def uncheck(self, selector: str, **kw: Any) -> None:
        self.locator(selector).uncheck(**kw)

    def set_checked(self, selector: str, checked: bool, **kw: Any) -> None:
        self.locator(selector).set_checked(checked, **kw)

    def hover(self, selector: str, **kw: Any) -> None:
        self.locator(selector).hover(**kw)

    def focus(self, selector: str, **kw: Any) -> None:
        self.locator(selector).focus(**kw)

    def select_option(self, selector: str, value: Any = None, **kw: Any) -> List[str]:
        return self.locator(selector).select_option(value, **kw)

    def set_input_files(self, selector: str, files: Any, **kw: Any) -> None:
        self.locator(selector).set_input_files(files, **kw)

    def dispatch_event(self, selector: str, type: str, event_init: Optional[Dict[str, Any]] = None, **kw: Any) -> None:
        self.locator(selector).dispatch_event(type, event_init, **kw)

    def drag_and_drop(self, source: str, target: str, **kw: Any) -> None:
        self.locator(source).drag_to(self.locator(target), **kw)

    def text_content(self, selector: str, **kw: Any) -> Optional[str]:
        return self.locator(selector).text_content(**kw)

    def inner_text(self, selector: str, **kw: Any) -> str:
        return self.locator(selector).inner_text(**kw)

    def inner_html(self, selector: str, **kw: Any) -> str:
        return self.locator(selector).inner_html(**kw)

    def get_attribute(self, selector: str, name: str, **kw: Any) -> Optional[str]:
        return self.locator(selector).get_attribute(name, **kw)

    def input_value(self, selector: str, **kw: Any) -> str:
        return self.locator(selector).input_value(**kw)

    def is_visible(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_visible()

    def is_hidden(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_hidden()

    def is_checked(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_checked(**kw)

    def is_enabled(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_enabled(**kw)

    def is_disabled(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_disabled(**kw)

    def is_editable(self, selector: str, **kw: Any) -> bool:
        return self.locator(selector).is_editable(**kw)

    def wait_for_selector(self, selector: str, state: Optional[str] = None, timeout: Optional[float] = None, **_: Any) -> None:
        """Wait until `selector` matches an element in `state` (default `visible`)."""
        self.locator(selector).wait_for(state=state, timeout=timeout)

    def eval_on_selector(self, selector: str, expression: str, arg: Any = None) -> Any:
        """Call `expression(element, arg)` on the first element matching
        `selector`, without waiting and without strict mode (Playwright's
        `page.$eval`); an error when nothing matches."""
        loc = self.locator(selector)
        req = loc._request("eval", {"arg": encode(arg)})
        req.first = True
        r = loc._page._locate(req, func=expression)
        if r.get("k") == "none":
            raise errors.usage(f'page.$eval: Failed to find element matching selector "{selector}"')
        return r.get("v")

    def eval_on_selector_all(self, selector: str, expression: str, arg: Any = None) -> Any:
        """Call `expression(elements, arg)` with every element matching
        `selector` (Playwright's `page.$$eval`)."""
        return self.locator(selector).evaluate_all(expression, arg)
