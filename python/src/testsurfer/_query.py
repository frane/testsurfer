"""Locator queries: the chain of steps a locator stores, how a chain
reads in messages (Playwright's notation, as the Node client prints it),
and the wire form vibesurfer's page engine resolves."""

from __future__ import annotations

import re
from typing import Any, Dict, List, Optional, Union

from ._serialize import pattern_flags

TextLike = Union[str, "re.Pattern[str]", "TextMatch"]


class TextMatch:
    """A text to match: a string, or a regular expression. The page
    evaluates patterns as JavaScript regular expressions, so a compiled
    Python pattern passes its source and its i, m and s flags."""

    __slots__ = ("text", "source", "flags")

    def __init__(self, text: Optional[str] = None, source: Optional[str] = None, flags: str = "") -> None:
        self.text = text
        self.source = source
        self.flags = flags

    @property
    def is_regex(self) -> bool:
        return self.source is not None

    def literal(self) -> str:
        """As a literal in Playwright's notation: `'text'` or `/source/flags`."""
        if self.source is not None:
            return f"/{self.source}/{self.flags}"
        return quote(self.text or "")

    def wire(self, exact: bool) -> Dict[str, Any]:
        """The engine's matcher form; `exact` applies to strings only."""
        if self.source is not None:
            return {"re": [self.source, self.flags]}
        return {"s": self.text, "exact": exact}

    def wire_plain(self) -> Dict[str, Any]:
        """The assertion engine's form (no `exact`)."""
        if self.source is not None:
            return {"re": [self.source, self.flags]}
        return {"s": self.text}

    def __eq__(self, other: object) -> bool:
        return isinstance(other, TextMatch) and (self.text, self.source, self.flags) == (other.text, other.source, other.flags)

    def __repr__(self) -> str:
        return self.literal()


def text_match(v: TextLike) -> TextMatch:
    if isinstance(v, TextMatch):
        return v
    if isinstance(v, re.Pattern):
        return TextMatch(source=v.pattern, flags=pattern_flags(v))
    if isinstance(v, str):
        return TextMatch(text=v)
    raise TypeError(f"expected a string or a compiled pattern, got {v!r}")


def quote(s: str) -> str:
    """A string in Playwright's locator notation: single quotes, escaped."""
    return "'" + s.replace("\\", "\\\\").replace("'", "\\'") + "'"


def _tri_json(v: Union[bool, str]) -> Any:
    return "mixed" if v == "mixed" else bool(v)


def _tri_text(v: Union[bool, str]) -> str:
    if v == "mixed":
        return "'mixed'"
    return "true" if v else "false"


class ByRole:
    """Options of `get_by_role`, as Playwright's `getByRole` takes them."""

    def __init__(
        self,
        name: Optional[TextLike] = None,
        exact: Optional[bool] = None,
        checked: Optional[Union[bool, str]] = None,
        disabled: Optional[bool] = None,
        expanded: Optional[bool] = None,
        include_hidden: Optional[bool] = None,
        level: Optional[int] = None,
        pressed: Optional[Union[bool, str]] = None,
        selected: Optional[bool] = None,
        name_full: bool = False,
    ) -> None:
        self.name = text_match(name) if name is not None else None
        self.exact = exact
        self.checked = checked
        self.disabled = disabled
        self.expanded = expanded
        self.include_hidden = include_hidden
        self.level = level
        self.pressed = pressed
        self.selected = selected
        # role= selector `[name="x"]`: whole string, case-insensitive.
        self.name_full = name_full

    def describe(self) -> str:
        parts = []
        if self.name is not None:
            parts.append(f"name: {self.name.literal()}")
        if self.exact is not None:
            parts.append(f"exact: {'true' if self.exact else 'false'}")
        if self.checked is not None:
            parts.append(f"checked: {_tri_text(self.checked)}")
        if self.disabled is not None:
            parts.append(f"disabled: {'true' if self.disabled else 'false'}")
        if self.expanded is not None:
            parts.append(f"expanded: {'true' if self.expanded else 'false'}")
        if self.include_hidden is not None:
            parts.append(f"includeHidden: {'true' if self.include_hidden else 'false'}")
        if self.level is not None:
            parts.append(f"level: {self.level}")
        if self.pressed is not None:
            parts.append(f"pressed: {_tri_text(self.pressed)}")
        if self.selected is not None:
            parts.append(f"selected: {'true' if self.selected else 'false'}")
        return f", {{ {', '.join(parts)} }}" if parts else ""

    def wire(self) -> Dict[str, Any]:
        o: Dict[str, Any] = {}
        if self.checked is not None:
            o["checked"] = _tri_json(self.checked)
        if self.disabled is not None:
            o["disabled"] = bool(self.disabled)
        if self.expanded is not None:
            o["expanded"] = bool(self.expanded)
        if self.include_hidden is not None:
            o["includeHidden"] = bool(self.include_hidden)
        if self.level is not None:
            o["level"] = int(self.level)
        if self.pressed is not None:
            o["pressed"] = _tri_json(self.pressed)
        if self.selected is not None:
            o["selected"] = bool(self.selected)
        if self.name is not None:
            if not self.name.is_regex and self.name_full:
                o["name"] = {"s": self.name.text, "full": True}
            else:
                o["name"] = self.name.wire(bool(self.exact))
        return o


class Filter:
    """Filters on a locator's matches: Playwright's `filter()` options."""

    def __init__(
        self,
        has_text: Optional[TextLike] = None,
        has_not_text: Optional[TextLike] = None,
        has: Optional["Chain"] = None,
        has_not: Optional["Chain"] = None,
        visible: Optional[bool] = None,
    ) -> None:
        self.has_text = text_match(has_text) if has_text is not None else None
        self.has_not_text = text_match(has_not_text) if has_not_text is not None else None
        self.has = has
        self.has_not = has_not
        self.visible = visible

    def describe(self) -> str:
        parts = []
        if self.has_text is not None:
            parts.append(f"hasText: {self.has_text.literal()}")
        if self.has_not_text is not None:
            parts.append(f"hasNotText: {self.has_not_text.literal()}")
        if self.has is not None:
            parts.append(f"has: {self.has.describe()}")
        if self.has_not is not None:
            parts.append(f"hasNot: {self.has_not.describe()}")
        if self.visible is not None:
            parts.append(f"visible: {'true' if self.visible else 'false'}")
        return f"filter({{ {', '.join(parts)} }})"

    def wire(self) -> Dict[str, Any]:
        o: Dict[str, Any] = {}
        if self.has_text is not None:
            o["hasText"] = self.has_text.wire(False)
        if self.has_not_text is not None:
            o["hasNotText"] = self.has_not_text.wire(False)
        if self.has is not None:
            o["has"] = self.has.wire()
        if self.has_not is not None:
            o["hasNot"] = self.has_not.wire()
        if self.visible is not None:
            o["visible"] = bool(self.visible)
        return o


class Query:
    """One kind of query a step runs. `k` names it; the rest are its fields."""

    def __init__(self, k: str, **fields: Any) -> None:
        self.k = k
        self.f = fields

    def describe(self) -> str:
        k, f = self.k, self.f
        if k == "role":
            return f"getByRole({quote(f['role'])}{f['options'].describe()})"
        if k == "text":
            return f"getByText({f['text'].literal()}{', { exact: true }' if f['exact'] else ''})"
        if k == "label":
            return f"getByLabel({f['text'].literal()}{', { exact: true }' if f['exact'] else ''})"
        if k == "css":
            return f"locator({quote(f['selector'])})"
        if k == "xpath":
            return f"locator({quote('xpath=' + f['xpath'])})"
        if k == "attr":
            method, value = f["method"], f["value"]
            if method == "locator":
                v = value.text if not value.is_regex else value.literal()
                return f"locator({quote(f['attr'] + '=' + v)})"
            ex = ", { exact: true }" if f["exact"] and method != "getByTestId" else ""
            return f"{method}({value.literal()}{ex})"
        if k == "and":
            return f"{f['l'].describe()}.and({f['r'].describe()})"
        if k == "or":
            return f"{f['l'].describe()}.or({f['r'].describe()})"
        if k == "frame":
            return "contentFrame()"
        if k == "self":
            return ""
        if k == "invalid":
            return f["selector"]
        if k == "handle":
            return "ElementHandle"
        return k

    def wire(self) -> Dict[str, Any]:
        k, f = self.k, self.f
        if k == "role":
            return {"k": "role", "role": f["role"], "o": f["options"].wire()}
        if k == "text":
            return {"k": "text", "t": f["text"].wire(f["exact"]), "light": f.get("light", False), "legacy": f.get("legacy", False)}
        if k == "label":
            return {"k": "label", "t": f["text"].wire(f["exact"])}
        if k == "css":
            return {"k": "css", "sel": f["selector"], "light": f.get("light", False)}
        if k == "xpath":
            return {"k": "xpath", "xp": f["xpath"]}
        if k == "attr":
            return {
                "k": "attr",
                "a": f["attr"],
                "t": f["value"].wire(f["exact"]),
                "testid": f["method"] in ("getByTestId", "locator"),
            }
        if k in ("and", "or"):
            return {"k": k, "l": f["l"].wire_checked(), "r": f["r"].wire_checked()}
        if k == "frame":
            return {"k": "frame"}
        if k == "self":
            return {"k": "self"}
        if k == "handle":
            return {"k": "handle", "id": f["id"]}
        if k == "invalid":
            raise ValueError(f"Error: {f['message']}")
        raise ValueError(f"Error: unknown query {k}")


def role_query(role: str, options: ByRole) -> Query:
    return Query("role", role=role, options=options)


def text_query(text: TextLike, exact: bool = False, light: bool = False, legacy: bool = False) -> Query:
    return Query("text", text=text_match(text), exact=exact, light=light, legacy=legacy)


def label_query(text: TextLike, exact: bool = False) -> Query:
    return Query("label", text=text_match(text), exact=exact)


def attr_query(method: str, attr: str, value: TextLike, exact: bool) -> Query:
    return Query("attr", method=method, attr=attr, value=text_match(value), exact=exact)


class Step:
    """One link of a chain: a query, its filters, and an optional index."""

    __slots__ = ("query", "filters", "index", "capture")

    def __init__(self, query: Query, filters: Optional[List[Filter]] = None, index: Optional[int] = None, capture: bool = False) -> None:
        self.query = query
        self.filters = filters or []
        self.index = index
        self.capture = capture

    def copy(self) -> "Step":
        return Step(self.query, list(self.filters), self.index, self.capture)


class Chain:
    """A locator's chain of steps."""

    __slots__ = ("steps",)

    def __init__(self, steps: List[Step]) -> None:
        self.steps = steps

    def describe(self) -> str:
        """The chain in Playwright's notation: `getByRole('button', { name: 'Go' }).first()`."""
        out = ""
        for s in self.steps:
            part = s.query.describe()
            for f in s.filters:
                part += "." + f.describe()
            if s.index is not None:
                if s.index == 0:
                    part += ".first()"
                elif s.index == -1:
                    part += ".last()"
                else:
                    part += f".nth({s.index})"
            if out == "":
                out = part.lstrip(".")
            elif part.startswith("."):
                out += part
            else:
                out += "." + part
        return out

    def wire_checked(self) -> List[Any]:
        """The chain in the engine's wire form; an unparsable selector raises ValueError here."""
        steps = []
        for i, s in enumerate(self.steps):
            if s.capture and s.index is not None:
                raise ValueError("Error: Can't query n-th element in a request with the capture.")
            q = s.query.wire()
            if s.query.k == "frame":
                # A frame hop names its <iframe> locator in errors.
                q["d"] = Chain(self.steps[:i]).describe()
            steps.append({"q": q, "f": [f.wire() for f in s.filters], "i": s.index})
        return steps

    def wire(self) -> List[Any]:
        """The wire form, for nested chains where an error surfaces later."""
        try:
            return self.wire_checked()
        except ValueError:
            return []

    def then(self, step: Step) -> "Chain":
        return Chain([*self.steps, step])

    def then_all(self, more: "Chain") -> "Chain":
        return Chain([*self.steps, *more.steps])

    def with_index(self, index: int) -> "Chain":
        steps = [s.copy() for s in self.steps]
        if not steps or steps[-1].index is not None:
            steps.append(Step(Query("self")))
        steps[-1].index = index
        return Chain(steps)

    def with_filter(self, f: Filter) -> "Chain":
        steps = [s.copy() for s in self.steps]
        if not steps or steps[-1].index is not None:
            steps.append(Step(Query("self")))
        steps[-1].filters.append(f)
        return Chain(steps)
