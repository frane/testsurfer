"""Playwright's string selector syntax, compiled to locator steps: `>>`
chains, the `css=`, `text=`, `xpath=`, `id=`, `data-testid=`, `role=`,
`nth=` and `visible=` engines, and `*` capture parts. CSS goes to the
engine whole: it handles Playwright's pseudo-classes."""

from __future__ import annotations

import re
from typing import List, Optional, Tuple

from ._query import ByRole, Chain, Filter, Query, Step, TextMatch, attr_query, text_query


class _Bad(Exception):
    pass


def steps(selector: str) -> Chain:
    """A selector string as chain steps. A selector that does not parse
    becomes a step that fails when the locator is used, as in Playwright."""
    try:
        return _parse_steps(selector)
    except _Bad as e:
        return Chain([Step(Query("invalid", selector=selector, message=str(e)))])


# A part: ("query", Query) | ("nth", int) | ("visible", bool)
Part = Tuple[str, object]


def _parse_steps(selector: str) -> Chain:
    parts = [_one_part(p) for p in split_top(selector, ">>")]
    capture = next((i for i, (_, c) in enumerate(parts) if c), None)
    if capture is not None and capture + 1 < len(parts):
        # A capture: keep the marked part's matches that contain the rest.
        head = _steps_of(parts[: capture + 1])
        rest = _steps_of(parts[capture + 1:])
        if not head.steps:
            raise _Bad("empty selector")
        tail = head.steps[-1]
        tail.filters.append(Filter(has=rest))
        tail.capture = True
        return head
    return _steps_of(parts)


def _steps_of(parts: List[Tuple[Part, bool]]) -> Chain:
    out: List[Step] = []
    for (kind, v), _ in parts:
        if kind == "nth":
            if not out:
                raise _Bad('"nth=" cannot start a selector')
            out[-1].index = v  # type: ignore[assignment]
        elif kind == "visible":
            if not out:
                raise _Bad('"visible=" cannot start a selector')
            out[-1].filters.append(Filter(visible=bool(v)))
        else:
            out.append(Step(v))  # type: ignore[arg-type]
    if not out:
        raise _Bad("empty selector")
    return Chain(out)


def split_top(s: str, sep: str) -> List[str]:
    """Split on a top-level separator, ignoring it inside quotes, brackets and parentheses."""
    out: List[str] = []
    depth, quote, start, i = 0, None, 0, 0
    n = len(s)
    while i < n:
        c = s[i]
        if quote is not None:
            if c == "\\":
                i += 1
            elif c == quote:
                quote = None
            i += 1
            continue
        # A quote opens a string only where one can start: a part's
        # start, or after `=`, `(` or `,`. Elsewhere it is a literal.
        before = s[start:i].rstrip()
        opens = before == "" or before[-1] in "=(,"
        if c in "\"'`" and opens:
            quote = c
        elif c in "([":
            depth += 1
        elif c in ")]":
            depth -= 1
        elif depth == 0 and s.startswith(sep, i):
            out.append(s[start:i])
            start = i + len(sep)
            i += len(sep)
            continue
        i += 1
    out.append(s[start:])
    return out


def unquote(v: str) -> Tuple[str, bool, Optional[str]]:
    """A quoted body: (value, quoted, trailing flag `i`/`s`)."""
    t = v.strip()
    if not t or t[0] not in "\"'`":
        return t, False, None
    q = t[0]
    body = t[1:]
    if len(body) >= 2 and body[-1] in "is" and body[-2] == q:
        end, flag = len(body) - 2, body[-1]
    elif body and body[-1] == q:
        end, flag = len(body) - 1, None
    else:
        return t, False, None
    value = []
    it = iter(body[:end])
    for c in it:
        if c == "\\":
            nxt = next(it, None)
            if nxt is not None:
                value.append(nxt)
        else:
            value.append(c)
    return "".join(value), True, flag


def parse_regex(v: str) -> Optional[TextMatch]:
    """`/source/flags` as a pattern."""
    t = v.strip()
    if not t.startswith("/"):
        return None
    rest = t[1:]
    end = rest.rfind("/")
    if end < 0:
        return None
    flags = rest[end + 1:]
    if not all("a" <= c <= "z" for c in flags):
        return None
    return TextMatch(source=rest[:end], flags=flags)


def _text_part(body: str) -> Query:
    rx = parse_regex(body)
    if rx is not None:
        return text_query(rx)
    # Only a quote right at the start makes a quoted body.
    if not body or body[0] not in "\"'`":
        return text_query(body.strip())
    value, quoted, flag = unquote(body)
    # "quoted" matches the element's own text, case-sensitively; a trailing i relaxes that.
    return text_query(value, exact=quoted and flag != "i", legacy=True)


ROLE_ATTRS = ["checked", "disabled", "expanded", "include-hidden", "level", "name", "pressed", "selected"]

_ROLE_SUPPORT = {
    "checked": ["checkbox", "menuitemcheckbox", "option", "radio", "switch", "menuitemradio", "treeitem"],
    "pressed": ["button"],
    "selected": ["row", "gridcell", "tab", "option", "columnheader", "rowheader", "treeitem"],
    "level": ["heading", "listitem", "row", "treeitem"],
}


def _role_attr(s: str):
    """One `[key op value flag]` of a role selector: (key, op, raw, flag, rest), or None."""
    if not s.startswith("["):
        return None
    inner = s[1:]
    key_end = 0
    for i, c in enumerate(inner):
        if c == "]" or c == "=" or c in "*~^$|":
            key_end = i
            break
        key_end = i + 1
    key = "".join(c for c in inner[:key_end] if not c.isspace())
    rest = inner[key_end:].lstrip()
    if rest.startswith("]"):
        return key, None, None, None, rest[1:]
    op = next((o for o in ["*=", "~=", "^=", "$=", "|=", "="] if rest.startswith(o)), None)
    if op is None:
        return None
    rest = rest[len(op):].lstrip()
    if not rest:
        return None
    first = rest[0]
    if first in "\"'/":
        esc, end = False, None
        for i in range(1, len(rest)):
            c = rest[i]
            if esc:
                esc = False
            elif c == "\\":
                esc = True
            elif c == first:
                end = i
                break
        if end is None:
            return None
        stop = end + 1
        if first == "/":
            while stop < len(rest) and "a" <= rest[stop] <= "z":
                stop += 1
        raw, after = rest[:stop], rest[stop:]
    else:
        m = re.search(r"[\]\s]", rest)
        ln = m.start() if m else len(rest)
        raw, after = rest[:ln], rest[ln:]
    after = after.lstrip()
    flag = None
    if after[:1] in ("i", "s") and after:
        flag = after[0]
        after = after[1:].lstrip()
    if not after.startswith("]"):
        return None
    return key, op, raw, flag, after[1:]


def _role_part(body: str) -> Query:
    """`role=button[name="OK"i][pressed]`, with Playwright's attribute grammar and errors."""
    src = body.strip()
    m = re.match(r"[A-Za-z]*", src)
    role_len = m.end() if m else 0
    role = src[:role_len].lower()
    if not role:
        raise _Bad("Error: Role must not be empty")
    o = ByRole()
    rest = src[role_len:].strip()
    while rest:
        a = _role_attr(rest)
        if a is None:
            raise _Bad(f'Error: Unexpected token while parsing role selector "role={src}"')
        key, op, raw, flag, after = a
        rest = after.strip()
        if key not in ROLE_ATTRS:
            names = ", ".join(f'"{x}"' for x in ROLE_ATTRS)
            raise _Bad(f'Error: Unknown attribute "{key}", must be one of {names}.')
        roles = _ROLE_SUPPORT.get(key)
        if roles is not None and role not in roles:
            names = ", ".join(f'"{x}"' for x in roles)
            raise _Bad(f'Error: "{key}" attribute is only supported for roles: {names}')
        quoted = raw is not None and raw[:1] in ("\"", "'")
        value = None if raw is None else (unquote(raw)[0] if quoted else raw)
        if op is not None and op != "=" and not (key == "name" and op == "*="):
            # As testsurfer for Node: `=` everywhere, and `*=` on `name`.
            raise _Bad(f"Error: cannot use {op} in attribute with non-string matching value")
        if key == "name":
            if value is None:
                raise _Bad('Error: "name" attribute must have a value')
            rx = None if quoted else parse_regex(raw or "")
            if rx is not None:
                o.name = rx
            elif op == "*=":
                o.name = TextMatch(text=value)
            else:
                o.name = TextMatch(text=value)
                if flag == "s":
                    o.exact = True
                else:
                    o.name_full = True
        elif key == "level":
            n = None
            if value is not None and not quoted:
                try:
                    n = int(value)
                except ValueError:
                    n = None
            if n is None or n < 0:
                raise _Bad('Error: "level" attribute must be compared to a number')
            o.level = n
        else:
            tri = key in ("checked", "pressed")
            if value is None:
                v = True
            elif value == "true" and not quoted:
                v = True
            elif value == "false" and not quoted:
                v = False
            elif value == "mixed" and tri:
                v = "mixed"
            elif tri:
                raise _Bad(f'Error: "{key}" must be one of true, false, "mixed"')
            else:
                raise _Bad(f'Error: "{key}" must be one of true, false')
            b = v is True
            if key == "checked":
                o.checked = v
            elif key == "pressed":
                o.pressed = v
            elif key == "disabled":
                o.disabled = b
            elif key == "expanded":
                o.expanded = b
            elif key == "selected":
                o.selected = b
            else:
                o.include_hidden = b
    return Query("role", role=role, options=o)


def _one_part(raw: str) -> Tuple[Part, bool]:
    """One part of a chain, and whether it is the capture (`*`) part."""
    part = raw.strip()
    # `*css=div >> span`: the result is the marked part, among those the rest matches inside.
    if part.startswith("*") and _engine_name(part[1:]) is not None:
        return _base_part(part[1:]), True
    return _base_part(part), False


def _engine_name(part: str) -> Optional[Tuple[str, str]]:
    """`name=` at the start of a part: the engine name and the body after `=`."""
    if not part or not (("a" <= part[0].lower() <= "z") or part[0] == "_"):
        return None
    m = re.match(r"[A-Za-z0-9_\-:]*", part)
    ln = m.end() if m else 0
    name = part[:ln]
    after = part[ln:].lstrip()
    if not after.startswith("="):
        return None
    body = after[1:]
    if ":" in name:
        _, suffix = name.split(":", 1)
        if suffix != "light":
            return None
    return name, body


def _base_part(part: str) -> Part:
    e = _engine_name(part)
    if e is not None:
        name, body = e
        if name in ("css", "css:light"):
            return "query", Query("css", selector=body.strip(), light=name == "css:light")
        if name == "text":
            return "query", _text_part(body)
        if name == "text:light":
            q = _text_part(body)
            q.f["light"] = True
            return "query", q
        if name == "xpath":
            return "query", Query("xpath", xpath=body.strip())
        if name in ("id", "data-testid", "data-test-id", "data-test"):
            return "query", attr_query("locator", name, unquote(body)[0], True)
        if name == "role":
            return "query", _role_part(body)
        if name == "nth":
            try:
                return "nth", int(body.strip())
            except ValueError:
                raise _Bad(f"Error: bad nth= index {body!r}") from None
        if name == "visible":
            return "visible", body.strip() != "false"
        raise _Bad(f'Unknown engine "{name}" while parsing selector {part}')
    if part.startswith("//") or part.startswith("..") or part.startswith("(//"):
        return "query", Query("xpath", xpath=part)
    # A quoted string alone is a text selector.
    if part[:1] in ("\"", "'", "`") and unquote(part)[1]:
        return "query", _text_part(part)
    return "query", Query("css", selector=part, light=False)
