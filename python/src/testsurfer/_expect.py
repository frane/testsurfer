"""Web-first assertions. Each matcher sends vibesurfer a read and a test
(engine/src/expect.ts); the daemon polls until the assertion holds or
the expect timeout passes, and a failure prints Playwright's message.

    expect(page.locator("#status")).to_have_text("Saved")
    expect(page.locator("li")).not_to_have_count(0)
    expect(page.locator("h1")).to_have_text(re.compile("^Welcome"))
"""

from __future__ import annotations

import json
import re
import time
from typing import TYPE_CHECKING, Any, Callable, Dict, List, Optional, Sequence, Union

from . import _errors as errors
from ._query import TextLike, TextMatch, text_match
from ._serialize import encode

if TYPE_CHECKING:
    from ._api import APIResponse
    from ._locator import Locator
    from ._page import Page

_defaults: Dict[str, Optional[float]] = {"timeout": None}


def _js(v: Any) -> str:
    """JSON as the Rust client prints it in messages."""
    return json.dumps(v, ensure_ascii=False, separators=(",", ":"))


def show_text(t: TextMatch) -> str:
    """A string as Playwright shows a value: JSON for strings, `/re/` for patterns."""
    return t.literal() if t.is_regex else _js(t.text)


def show(v: Any) -> str:
    return "null" if v is None else _js(v)


def normalize(s: str) -> str:
    """Playwright's text normalization: zero-width characters out, whitespace collapsed."""
    return " ".join(s.replace("​", "").replace("­", "").split())


class Spec:
    """What a matcher's header and lines print."""

    def __init__(self, name: str, arg: str, expected: str, labels: Optional[tuple] = None) -> None:
        self.name = name
        self.arg = arg
        self.expected = expected
        self.expected_label = labels[0] if labels else None
        self.received_label = labels[1] if labels else None


class Sample:
    """One reading of the page, as a failure prints it."""

    def __init__(self, found: bool = False, received: Optional[str] = None, diff: Optional[str] = None, log: Optional[List[str]] = None) -> None:
        self.found = found
        self.received = received
        # Replaces the Expected/Received lines (array matchers).
        self.diff = diff
        self.log = log


def array_diff(expected: Sequence[TextMatch], received: Sequence[str], matched: Sequence[bool]) -> str:
    """jest-style diff of two string lists, as Playwright prints array mismatches."""
    lines: List[str] = []
    minus = plus = 0
    for i in range(max(len(expected), len(received))):
        e = show_text(expected[i]) if i < len(expected) else None
        r = _js(received[i]) if i < len(received) else None
        if e is not None and r is not None and i < len(matched) and matched[i]:
            lines.append(f"    {r},")
            continue
        if e is not None:
            lines.append(f"-   {e},")
            minus += 1
        if r is not None:
            lines.append(f"+   {r},")
            plus += 1
    out = [f"- Expected  - {minus}", f"+ Received  + {plus}", "", "  Array ["]
    out.extend(lines)
    out.append("  ]")
    return "\n".join(out)


def array_out(expected: Sequence[TextMatch], received: Sequence[str], matched: Sequence[bool], negated: bool) -> Sample:
    if negated:
        return Sample(found=True, received=_js(list(received)))
    return Sample(found=True, diff=array_diff(expected, received, matched))


def resolved_log(n: int) -> List[str]:
    return [f"locator resolved to {n} element{'' if n == 1 else 's'}"]


def list_json(items: Sequence[TextMatch]) -> str:
    return _js([t.literal() if t.is_regex else t.text for t in items])


def render(subject: str, locator: Optional[str], spec: Spec, negated: bool, timeout: float, last: Optional[Sample], error: Optional[str], custom: Optional[str]) -> str:
    """The failure message, in Playwright's layout."""
    not_ = "not." if negated else ""
    ms = int(timeout)
    out: List[str] = []
    if custom is not None:
        out += [custom, ""]
    out.append(f"expect({subject}).{not_}{spec.name}({spec.arg}) failed")
    out.append("")
    expected = ("not " if negated and not spec.expected.startswith("predicate to") else "") + spec.expected
    loc = [("Locator", locator)] if locator is not None else []
    if error is not None:
        out += [f"{k}: {v}" for k, v in loc]
        out.append(f"Expected: {expected}")
        out.append(error)
    elif last is None or not last.found:
        out += [f"{k}: {v}" for k, v in loc]
        out.append(f"Expected: {expected}")
        out.append(f"Timeout: {ms}ms")
        out.append("Error: element(s) not found")
    elif last.diff is not None:
        out += [f"{k}: {v}" for k, v in loc]
        out.append(f"Timeout: {ms}ms")
        out.append(last.diff)
    else:
        received = last.received or ""
        el = spec.expected_label or "Expected"
        rl = spec.received_label or "Received"
        if el == "Expected" and rl == "Received":
            out += [f"{k}:  {v}" for k, v in loc]
            out.append(f"Expected: {expected}")
            out.append(f"Received: {received}")
            out.append(f"Timeout:  {ms}ms")
        else:
            # Playwright aligns the two values, except in a negated message.
            w = 0 if negated else max(len(el), len(rl)) + 2
            out += [f"{k}: {v}" for k, v in loc]

            def label(l: str) -> str:
                return f"{l + ':':<{w}}" if w > 0 else f"{l}: "

            out.append(f"{label(el)}{expected}")
            out.append(f"{label(rl)}{received}")
            out.append(f"Timeout: {ms}ms")
    log = [f'Expect "{"not " if negated else ""}{spec.name}" with timeout {ms}ms']
    if locator is not None:
        log.append(f"waiting for {locator}")
    if last is not None and last.log:
        log += last.log
    if last is not None and error is None and last.found and last.diff is None and last.received is not None:
        r = last.received
        v = r if r[:1] in ('"', "[", "{") else _js(r)
        log.append(f"  - unexpected value {v}")
    out.append("")
    out.append("Call log:")
    for l in log:
        out.append(f"  {l}" if l.startswith("  ") else f"  - {l}")
    out.append("")
    return "\n".join(out)


def error_line(e: errors.Error) -> tuple:
    """An error during an assertion as one "Error: ..." line, and whether it is fatal."""
    fatal = e.kind == errors.STRICT_MODE or e.message.startswith("Error: ")
    msg = e.message.rstrip("\n")
    # "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
    i = msg.find(": Error: ")
    bare = msg[i + 2:] if i >= 0 and " " not in msg[:i] else msg
    if bare.startswith("Error: "):
        return bare, fatal
    j = bare.find(": ")
    stripped = bare[j + 2:] if j >= 0 and " " not in bare[:j] else bare
    return f"Error: {stripped}", fatal


class LocatorAssertions:
    """Assertions on a locator; see `expect`. Every `to_*` matcher has a
    `not_to_*` twin, and `.not_` negates the next one."""

    def __init__(self, locator: "Locator", negated: bool = False, message: Optional[str] = None) -> None:
        self._locator = locator
        self._negated = negated
        self._message = message

    @property
    def not_(self) -> "LocatorAssertions":
        """The opposite assertion."""
        return LocatorAssertions(self._locator, not self._negated, self._message)

    def __getattr__(self, name: str) -> Any:
        if name.startswith("not_to_"):
            return getattr(self.not_, name[4:])
        raise AttributeError(name)

    def _budget(self, timeout: Optional[float]) -> float:
        if timeout is not None:
            return timeout
        if _defaults["timeout"] is not None:
            return _defaults["timeout"]
        return self._locator._page._timeouts["expect"]

    def _fail(self, spec: Spec, budget: float, last: Optional[Sample], error: Optional[str]) -> errors.Error:
        return errors.ExpectError(render("locator", str(self._locator), spec, self._negated, budget, last, error, self._message))

    def _check(self, spec: Spec, read: Any, test: Any, missing_ok: bool, timeout: Optional[float], to_sample: Callable[[Dict[str, Any]], Sample]) -> None:
        """Send the check, let the daemon poll it, and render a failure."""
        budget = self._budget(timeout)
        deadline = time.monotonic() + budget / 1000.0
        args = {"read": read, "test": test, "missingOk": missing_ok, "not": self._negated}
        try:
            req = self._locator._request("expect", args)
        except errors.Error as e:
            raise self._fail(spec, budget, None, error_line(e)[0]) from None
        req.many = True
        while True:
            left = max((deadline - time.monotonic()) * 1000.0, 1.0)
            try:
                r = self._locator._page._locate_waiting(req, left)
            except errors.Error as e:
                line, fatal = error_line(e)
                if fatal or time.monotonic() >= deadline:
                    raise self._fail(spec, budget, None, line) from None
                # Not fatal (a navigation under the call): wait on.
                time.sleep(0.05)
                continue
            if r.get("k") == "ok":
                return
            if r.get("k") == "strict":
                line, _ = error_line(self._locator._strict_error(f"expect.{spec.name}", r))
                raise self._fail(spec, budget, None, line)
            s = r.get("sample")
            s = s if isinstance(s, dict) else {}
            if not s.get("found") and not s.get("missingOk"):
                raise self._fail(spec, budget, Sample(), None)
            out = to_sample(s)
            if out.log is None and isinstance(s.get("p"), str):
                out.log = [f"locator resolved to {s['p']}"]
            raise self._fail(spec, budget, out, None)

    def _state(self, name: str, yes: str, no: str, op: str, want: bool, timeout: Optional[float]) -> None:
        """A boolean element state: passes when `op` reads `want`."""
        spec = Spec(name, "", yes if want else no)
        self._check(
            spec,
            {"op": op},
            {"t": "eq", "v": want},
            False,
            timeout,
            lambda s: Sample(found=True, received=yes if s.get("r") is True else no),
        )

    def _maybe_negated(self, flag: Optional[bool]) -> "LocatorAssertions":
        return self if flag is None or flag else self.not_

    def to_be_visible(self, visible: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        if visible is False:
            return self.not_._visible(timeout)
        self._visible(timeout)

    def _visible(self, timeout: Optional[float]) -> None:
        spec = Spec("toBeVisible", "", "visible")
        self._check(
            spec,
            {"op": "visible"},
            {"t": "eq", "v": True},
            self._negated,
            timeout,
            lambda s: Sample(found=bool(s.get("found")), received="visible" if s.get("r") is True else "hidden"),
        )

    def to_be_hidden(self, timeout: Optional[float] = None) -> None:
        spec = Spec("toBeHidden", "", "hidden")
        self._check(
            spec,
            {"op": "visible"},
            {"t": "eq", "v": False},
            not self._negated,
            timeout,
            lambda s: Sample(found=bool(s.get("found")), received="visible" if s.get("r") is True else "hidden"),
        )

    def to_be_attached(self, attached: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        a = self._maybe_negated(attached)
        spec = Spec("toBeAttached", "", "attached")
        a._check(
            spec,
            {"op": "count", "many": True},
            {"t": "attached", "v": True},
            False,
            timeout,
            lambda s: Sample(found=True, received="attached" if (s.get("n") or 0) > 0 else "detached"),
        )

    def to_be_checked(self, checked: Optional[bool] = None, indeterminate: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        self._checked(checked is not False, timeout)

    def to_be_unchecked(self, timeout: Optional[float] = None) -> None:
        self._checked(False, timeout)

    def _checked(self, want: bool, timeout: Optional[float]) -> None:
        def word(c: bool) -> str:
            return "checked" if c else "unchecked"

        spec = Spec("toBeChecked", "" if want else "{ checked: false }", word(want))

        def sample(s: Dict[str, Any]) -> Sample:
            r = s.get("r")
            c = r.get("c") if isinstance(r, dict) else None
            if isinstance(c, bool):
                return Sample(found=True, received=word(c))
            return Sample()

        self._check(spec, {"op": "checkedMixed"}, {"t": "checked", "want": want}, False, timeout, sample)

    def to_be_disabled(self, timeout: Optional[float] = None) -> None:
        self._state("toBeDisabled", "disabled", "enabled", "disabled", True, timeout)

    def to_be_enabled(self, enabled: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        self._maybe_negated(enabled)._state("toBeEnabled", "disabled", "enabled", "disabled", False, timeout)

    def to_be_editable(self, editable: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        self._maybe_negated(editable)._state("toBeEditable", "editable", "readOnly", "editable", True, timeout)

    def to_be_focused(self, timeout: Optional[float] = None) -> None:
        self._state("toBeFocused", "focused", "inactive", "focused", True, timeout)

    def to_be_empty(self, timeout: Optional[float] = None) -> None:
        self._state("toBeEmpty", "empty", "notEmpty", "empty", True, timeout)

    def to_be_in_viewport(self, ratio: Optional[float] = None, timeout: Optional[float] = None) -> None:
        """The element intersects the viewport (by at least `ratio` when given)."""
        arg = "" if ratio is None else f"{{ ratio: {ratio} }}"
        spec = Spec("toBeInViewport", arg, "in viewport")

        def sample(s: Dict[str, Any]) -> Sample:
            r = s.get("r")
            v = float(r) if isinstance(r, (int, float)) and not isinstance(r, bool) else 0.0
            return Sample(found=True, received=f"viewport ratio {int(v) if v.is_integer() else v}")

        self._check(spec, {"op": "inViewport"}, {"t": "ratio", "min": ratio}, False, timeout, sample)

    def to_have_text(
        self,
        expected: Union[TextLike, Sequence[TextLike]],
        use_inner_text: Optional[bool] = None,
        ignore_case: Optional[bool] = None,
        timeout: Optional[float] = None,
    ) -> None:
        """The element's text equals `expected` (whitespace-normalized) or
        matches the pattern; a list checks each match, in order."""
        if isinstance(expected, (list, tuple)):
            return self._texts("toHaveText", [text_match(t) for t in expected], False, use_inner_text, ignore_case, timeout)
        self._text("toHaveText", text_match(expected), False, use_inner_text, ignore_case, timeout)

    def to_contain_text(
        self,
        expected: Union[TextLike, Sequence[TextLike]],
        use_inner_text: Optional[bool] = None,
        ignore_case: Optional[bool] = None,
        timeout: Optional[float] = None,
    ) -> None:
        """The element's text contains `expected` or matches the pattern; a
        list finds matches whose texts contain each, in order."""
        if isinstance(expected, (list, tuple)):
            return self._texts("toContainText", [text_match(t) for t in expected], True, use_inner_text, ignore_case, timeout)
        self._text("toContainText", text_match(expected), True, use_inner_text, ignore_case, timeout)

    def _text(self, name: str, expected: TextMatch, substring: bool, inner: Optional[bool], ignore_case: Optional[bool], timeout: Optional[float]) -> None:
        labels = None
        if expected.is_regex:
            labels = ("Expected pattern", "Received string")
        elif substring:
            labels = ("Expected substring", "Received string")
        spec = Spec(name, "expected", show_text(expected), labels)
        op = "innerText" if inner else "elText"
        is_re = expected.is_regex

        def sample(s: Dict[str, Any]) -> Sample:
            t = s.get("r") if isinstance(s.get("r"), str) else ""
            return Sample(found=True, received=_js(t if is_re else normalize(t)))

        self._check(
            spec,
            {"op": op},
            {"t": "text", "e": expected.wire_plain(), "substring": substring, "ignoreCase": ignore_case},
            False,
            timeout,
            sample,
        )

    def _texts(self, name: str, expected: List[TextMatch], substring: bool, inner: Optional[bool], ignore_case: Optional[bool], timeout: Optional[float]) -> None:
        spec = Spec(name, "expected", list_json(expected))
        op = "innerTexts" if inner else "elTexts"
        negated = self._negated

        def sample(s: Dict[str, Any]) -> Sample:
            texts = [x for x in (s.get("r") or []) if isinstance(x, str)] if isinstance(s.get("r"), list) else []
            m = s.get("m") if isinstance(s.get("m"), list) else []
            out = array_out(expected, texts, m, negated)
            out.log = resolved_log(len(texts))
            return out

        self._check(
            spec,
            {"op": op, "many": True},
            {"t": "texts", "e": [t.wire_plain() for t in expected], "substring": substring, "ignoreCase": ignore_case},
            False,
            timeout,
            sample,
        )

    def to_have_value(self, value: TextLike, timeout: Optional[float] = None) -> None:
        """The field's value equals `value` exactly, or matches the pattern."""
        e = text_match(value)
        spec = Spec("toHaveValue", "expected", show_text(e))
        self._check(spec, {"op": "value"}, {"t": "text", "e": e.wire_plain(), "normalize": False}, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_values(self, values: Sequence[TextLike], timeout: Optional[float] = None) -> None:
        """A multi-select's selected values."""
        expected = [text_match(v) for v in values]
        spec = Spec("toHaveValues", "expected", list_json(expected))
        negated = self._negated

        def sample(s: Dict[str, Any]) -> Sample:
            v = [x for x in s.get("r") if isinstance(x, str)] if isinstance(s.get("r"), list) else []
            # A one-element read carries no per-item matches; compare as shown.
            m = [(not e.is_regex and e.text == x) for x, e in zip(v, expected)]
            return array_out(expected, v, m, negated)

        self._check(spec, {"op": "values"}, {"t": "texts", "e": [t.wire_plain() for t in expected], "normalize": False}, False, timeout, sample)

    def to_have_attribute(self, name: str, value: Optional[TextLike] = None, ignore_case: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """The attribute is present, and with `value`, equals it or matches the pattern."""
        v = None if value is None else text_match(value)
        if v is None:
            spec = Spec("toHaveAttribute", "expected", "have attribute")
        elif v.is_regex:
            spec = Spec("toHaveAttribute", "expected", show_text(v), ("Expected pattern", "Received string"))
        else:
            spec = Spec("toHaveAttribute", "expected", show_text(v))
        test: Dict[str, Any] = {"t": "attr", "normalize": False}
        if v is not None:
            test["e"] = v.wire_plain()
        if ignore_case is not None:
            test["ignoreCase"] = ignore_case

        def sample(s: Dict[str, Any]) -> Sample:
            r = s.get("r") if isinstance(s.get("r"), str) else None
            if v is None:
                received = "have attribute" if r is not None else "not have attribute"
            elif r is None:
                # null and "" print alike, so say that instead of a confusing "null".
                if v.is_regex:
                    received = '""'
                elif v.text == "":
                    received = "serializes to the same string"
                else:
                    received = "null"
            else:
                received = _js(r)
            return Sample(found=True, received=received)

        self._check(spec, {"op": "attr", "args": {"name": name}}, test, False, timeout, sample)

    def to_have_class(self, expected: TextLike, timeout: Optional[float] = None) -> None:
        """The class attribute equals `expected` (whitespace-normalized) or matches the pattern."""
        e = text_match(expected)
        spec = Spec("toHaveClass", "expected", show_text(e), ("Expected pattern", "Received string") if e.is_regex else None)
        self._check(
            spec,
            {"op": "attr", "args": {"name": "class"}},
            {"t": "text", "e": e.wire_plain()},
            False,
            timeout,
            lambda s: Sample(found=True, received=_js(s.get("r") if isinstance(s.get("r"), str) else "")),
        )

    def to_contain_class(self, expected: str, timeout: Optional[float] = None) -> None:
        """Every class in `expected` is present."""
        spec = Spec("toContainClass", "expected", _js(expected), ("Expected", "Received"))
        self._check(
            spec,
            {"op": "attr", "args": {"name": "class"}},
            {"t": "classes", "e": expected},
            False,
            timeout,
            lambda s: Sample(found=True, received=_js(s.get("r") if isinstance(s.get("r"), str) else "")),
        )

    def to_have_id(self, id: TextLike, timeout: Optional[float] = None) -> None:
        e = text_match(id)
        spec = Spec("toHaveId", "expected", show_text(e))
        self._check(
            spec,
            {"op": "attr", "args": {"name": "id"}},
            {"t": "text", "e": e.wire_plain(), "normalize": False},
            False,
            timeout,
            lambda s: Sample(found=True, received=_js(s.get("r") if isinstance(s.get("r"), str) else "")),
        )

    def to_have_css(self, name: str, value: TextLike, timeout: Optional[float] = None) -> None:
        """A computed style property equals `value` or matches the pattern."""
        e = text_match(value)
        spec = Spec("toHaveCSS", "expected", show_text(e))
        self._check(spec, {"op": "css", "args": {"name": name}}, {"t": "text", "e": e.wire_plain(), "normalize": False}, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_js_property(self, name: str, value: Any, timeout: Optional[float] = None) -> None:
        """A JavaScript property of the element equals `value` (deeply)."""
        spec = Spec("toHaveJSProperty", "expected", show(value))
        self._check(spec, {"op": "prop", "args": {"name": name}}, {"t": "eq", "v": encode(value), "ser": True}, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_role(self, role: str, timeout: Optional[float] = None) -> None:
        spec = Spec("toHaveRole", "expected", _js(role))
        self._check(spec, {"op": "role"}, {"t": "eq", "v": role}, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_accessible_name(self, name: TextLike, ignore_case: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        e = text_match(name)
        spec = Spec("toHaveAccessibleName", "expected", show_text(e))
        test: Dict[str, Any] = {"t": "text", "e": e.wire_plain()}
        if ignore_case is not None:
            test["ignoreCase"] = ignore_case
        self._check(spec, {"op": "name"}, test, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_accessible_description(self, description: TextLike, ignore_case: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        e = text_match(description)
        spec = Spec("toHaveAccessibleDescription", "expected", show_text(e))
        test: Dict[str, Any] = {"t": "text", "e": e.wire_plain()}
        if ignore_case is not None:
            test["ignoreCase"] = ignore_case
        self._check(spec, {"op": "description"}, test, False, timeout, lambda s: Sample(found=True, received=show(s.get("r"))))

    def to_have_count(self, count: int, timeout: Optional[float] = None) -> None:
        """The locator matches `count` elements."""
        spec = Spec("toHaveCount", "expected", str(count))

        def sample(s: Dict[str, Any]) -> Sample:
            r = s.get("r")
            n = r if isinstance(r, int) and not isinstance(r, bool) else 0
            return Sample(found=True, received=str(n), log=resolved_log(n))

        self._check(spec, {"op": "count", "many": True}, {"t": "count", "v": count}, False, timeout, sample)

    def to_match_aria_snapshot(self, expected: str, timeout: Optional[float] = None) -> None:
        """The element's accessibility subtree matches `expected` (one
        `- role "name"` line per node, children indented under a colon;
        see vibesurfer's docs/PRIMITIVES.md 19g)."""
        from ._aria import aria

        budget = self._budget(timeout)
        got = aria(self._locator._page, self._locator, expected, 0 if self._negated else budget)
        if (got["matched"] is True) != self._negated:
            return
        not_ = "not." if self._negated else ""
        received = f"\n{got['text']}" if got["found"] else "<element(s) not found>"
        raise errors.ExpectError(
            f"expect(locator).{not_}toMatchAriaSnapshot(expected) failed\n\nLocator: {self._locator}\nExpected: \n{expected.strip()}\nReceived: {received}\nTimeout: {int(budget)}ms\n"
        )

    def to_have_screenshot(self, name: str, **options: Any) -> None:
        """The element looks like its baseline `name` (see `testsurfer.snapshot`)."""
        from ._snapshot import assert_screenshot

        if self._negated:
            raise errors.usage("toHaveScreenshot cannot be negated")
        budget = options.get("timeout")
        budget = self._budget(None) if budget is None else budget
        loc = self._locator
        assert_screenshot(str(loc), name, options, budget, lambda: loc.screenshot())


class PageAssertions:
    """Assertions on a page; see `expect`."""

    def __init__(self, page: "Page", negated: bool = False, message: Optional[str] = None) -> None:
        self._page = page
        self._negated = negated
        self._message = message

    @property
    def not_(self) -> "PageAssertions":
        return PageAssertions(self._page, not self._negated, self._message)

    def __getattr__(self, name: str) -> Any:
        if name.startswith("not_to_"):
            return getattr(self.not_, name[4:])
        raise AttributeError(name)

    def _budget(self, timeout: Optional[float]) -> float:
        if timeout is not None:
            return timeout
        if _defaults["timeout"] is not None:
            return _defaults["timeout"]
        return self._page._timeouts["expect"]

    def _poll(self, spec: Spec, expr: str, timeout: Optional[float]) -> None:
        """Poll `expr` (a page expression yielding `[value, pass]`) until it
        passes, or fails when negated. The test runs in the page, so a
        pattern is a JavaScript regular expression, as everywhere else."""
        backoff = [0, 20, 50, 100, 100, 250]
        budget = self._budget(timeout)
        deadline = time.monotonic() + budget / 1000.0
        last = None
        attempt = 0
        while True:
            try:
                v, ok = self._page.evaluate(expr)
                if bool(ok) != self._negated:
                    return
                last = v
            except (errors.Error, TypeError, ValueError):
                pass
            if time.monotonic() >= deadline:
                break
            time.sleep(backoff[min(attempt, len(backoff) - 1)] / 1000.0)
            attempt += 1
        sample = None if last is None else Sample(found=True, received=_js(last))
        raise errors.ExpectError(render("page", None, spec, self._negated, budget, sample, None, self._message))

    def to_have_url(self, url_or_reg_exp: TextLike, ignore_case: Optional[bool] = None, timeout: Optional[float] = None) -> None:
        """The page URL equals `url_or_reg_exp` (resolved against the base URL) or matches the pattern."""
        e = text_match(url_or_reg_exp)
        if not e.is_regex:
            e = TextMatch(text=self._page._resolve_url(e.text or ""))
        if ignore_case and e.is_regex and "i" not in e.flags:
            e = TextMatch(source=e.source, flags=e.flags + "i")
        spec = Spec("toHaveURL", "expected", show_text(e))
        self._poll(spec, page_test("location.href", e, False), timeout)

    def to_have_title(self, title_or_reg_exp: TextLike, timeout: Optional[float] = None) -> None:
        """The document title equals the string (whitespace-normalized) or matches the pattern."""
        e = text_match(title_or_reg_exp)
        spec = Spec("toHaveTitle", "expected", show_text(e))
        self._poll(spec, page_test("document.title", e, True), timeout)

    def to_have_screenshot(self, name: str, **options: Any) -> None:
        """The page looks like its baseline `name` (see `testsurfer.snapshot`)."""
        from ._snapshot import assert_screenshot

        if self._negated:
            raise errors.usage("toHaveScreenshot cannot be negated")
        budget = options.get("timeout")
        budget = self._budget(None) if budget is None else budget
        page = self._page
        full = bool(options.get("full_page"))
        assert_screenshot("page", name, options, budget, lambda: page.screenshot(full_page=full))


def page_test(value_expr: str, want: TextMatch, normalized: bool) -> str:
    """A page expression yielding `[value, matches]` for `value_expr`
    against `want`: whitespace-normalized when `normalized`, a pattern
    tested as a JavaScript regular expression."""
    norm = "(function(s){return String(s).replace(/[\\u200b\\u00ad]/g,'').trim().replace(/\\s+/g,' ');})"
    if want.is_regex:
        test = f"new RegExp({_js(want.source)}, {_js(want.flags)}).test(v)"
    elif normalized:
        test = f"{norm}(v) === {norm}({_js(want.text)})"
    else:
        test = f"v === {_js(want.text)}"
    return f"(function(){{var v={value_expr};return [v, {test}];}})()"


class APIResponseAssertions:
    """Assertions on an API response."""

    def __init__(self, response: "APIResponse", negated: bool = False, message: Optional[str] = None) -> None:
        self._response = response
        self._negated = negated
        self._message = message

    @property
    def not_(self) -> "APIResponseAssertions":
        return APIResponseAssertions(self._response, not self._negated, self._message)

    def to_be_ok(self) -> None:
        if self._response.ok != self._negated:
            return
        not_ = "not " if self._negated else ""
        head = f"{self._message}\n\n" if self._message else ""
        raise errors.ExpectError(f"{head}Response status expected {not_}to be within [200..299] range, was '{self._response.status}'")

    def not_to_be_ok(self) -> None:
        self.not_.to_be_ok()


class _Expect:
    """`expect(locator)`, `expect(page)` or `expect(api_response)`, with an
    optional message printed above a failure."""

    def __call__(self, actual: Any, message: Optional[str] = None) -> Any:
        from ._api import APIResponse
        from ._locator import Locator
        from ._page import Page

        if isinstance(actual, Locator):
            return LocatorAssertions(actual, False, message)
        if isinstance(actual, Page):
            return PageAssertions(actual, False, message)
        if isinstance(actual, APIResponse):
            return APIResponseAssertions(actual, False, message)
        raise errors.usage(f"expect: cannot assert on {actual!r}; for plain values use `assert` or `expect_poll`")

    def set_options(self, timeout: Optional[float] = None) -> None:
        """The default timeout of every later assertion, in ms (None restores the page's)."""
        _defaults["timeout"] = timeout

    def poll(self, fn: Callable[[], Any], timeout: Optional[float] = None, intervals: Optional[Sequence[float]] = None) -> "Poll":
        return Poll(fn, timeout, intervals)


expect = _Expect()


class Poll:
    """A value assertion that polls; see `expect_poll`."""

    def __init__(self, fn: Callable[[], Any], timeout: Optional[float] = None, intervals: Optional[Sequence[float]] = None) -> None:
        self._fn = fn
        self._timeout = 5000.0 if timeout is None else timeout
        self._intervals = list(intervals) if intervals else [100, 250, 500, 1000]

    def _until(self, name: str, want_text: str, test: Callable[[Any], bool]) -> None:
        deadline = time.monotonic() + self._timeout / 1000.0
        last: Any = None
        attempt = 0
        while True:
            try:
                v = self._fn()
                if test(v):
                    return
                last = ("value", v)
            except Exception as e:  # noqa: BLE001 - a failed read is a reading too
                last = ("error", e)
            if time.monotonic() >= deadline:
                break
            time.sleep(self._intervals[min(attempt, len(self._intervals) - 1)] / 1000.0)
            attempt += 1
        if last is None:
            received = "nothing"
        elif last[0] == "error":
            received = f"error: {last[1]}"
        else:
            received = repr(last[1])
        raise errors.ExpectError(f"expect.poll: Timeout {int(self._timeout)}ms exceeded.\n\nExpected: {want_text}\nReceived: {received}\n")

    def to_equal(self, expected: Any) -> None:
        """Wait until the value equals `expected`."""
        self._until("toEqual", repr(expected), lambda v: v == expected)

    def to_be(self, expected: Any) -> None:
        self._until("toBe", repr(expected), lambda v: v == expected)

    def to_be_truthy(self) -> None:
        self._until("toBeTruthy", "truthy", bool)

    def to_match(self, pattern: Union[str, "re.Pattern[str]"]) -> None:
        rx = re.compile(pattern) if isinstance(pattern, str) else pattern
        self._until("toMatch", f"/{rx.pattern}/", lambda v: isinstance(v, str) and rx.search(v) is not None)


def expect_poll(fn: Callable[[], Any], timeout: Optional[float] = None, intervals: Optional[Sequence[float]] = None) -> Poll:
    """Poll `fn()` until its value passes, as Playwright's `expect.poll`:
    `expect_poll(lambda: page.title()).to_equal("Done")`. `timeout` and
    `intervals` (the pauses between reads; the last repeats) in ms."""
    return Poll(fn, timeout, intervals)
