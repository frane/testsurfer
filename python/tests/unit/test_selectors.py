"""Selectors, chains, stream parsing, URL matching and failure messages, without a daemon."""

import base64
import re

from testsurfer import _errors as errors
from testsurfer._expect import Sample, Spec, array_diff, error_line, render
from testsurfer._net import UrlMatcher, glob_to_regex, parse_stream
from testsurfer._query import ByRole, Chain, Query, Step, TextMatch, quote, text_query
from testsurfer._selector import split_top, steps
from testsurfer._snapshot import Image, decode_png, diff, encode_png


def describe(s):
    return steps(s).describe()


def test_chains_read_as_playwright_prints_them():
    c = Chain([Step(Query("role", role="button", options=ByRole(name="Go"))), Step(Query("css", selector="span"), index=0)])
    assert c.describe() == "getByRole('button', { name: 'Go' }).locator('span').first()"
    t = Chain([Step(text_query(re.compile("a'b", re.I)))])
    assert t.describe() == "getByText(/a'b/i)"
    assert quote("it's") == "'it\\'s'"


def test_the_wire_form_is_what_the_engine_reads():
    c = Chain([Step(Query("css", selector="#b", light=False))])
    assert c.wire() == [{"q": {"k": "css", "sel": "#b", "light": False}, "f": [], "i": None}]
    role = ByRole(name="OK", name_full=True)
    assert role.wire() == {"name": {"s": "OK", "full": True}}
    bad = Chain([Step(Query("invalid", selector="x", message="nope"))])
    try:
        bad.wire_checked()
        raise AssertionError("an invalid step must fail")
    except ValueError as e:
        assert str(e) == "Error: nope"


def test_an_index_after_an_index_needs_a_self_step():
    c = Chain([Step(Query("css", selector="li"), index=1)])
    again = c.with_index(0)
    assert len(again.steps) == 2
    assert again.describe() == "locator('li').nth(1).first()"


def test_engines_and_chains():
    assert describe("#a >> .b") == "locator('#a').locator('.b')"
    assert describe("text=Sign in") == "getByText('Sign in')"
    assert describe('text="Sign in"') == "getByText('Sign in', { exact: true })"
    assert describe("'Sign in'i") == "getByText('Sign in')"
    assert describe("text=/sign in/i") == "getByText(/sign in/i)"
    assert describe("//div[@id='x']") == "locator('xpath=//div[@id=\\'x\\']')"
    assert describe("data-testid=save") == "locator('data-testid=save')"
    assert describe("li >> nth=1") == "locator('li').nth(1)"
    assert describe("button >> visible=true") == "locator('button').filter({ visible: true })"


def test_separators_inside_quotes_and_brackets_do_not_split():
    assert split_top('a[title="x >> y"] >> b', ">>") == ['a[title="x >> y"] ', " b"]
    assert split_top("text=/let's/ >> span", ">>") == ["text=/let's/ ", " span"]


def test_role_selectors_take_playwright_attributes():
    assert describe('role=button[name="OK"i]') == "getByRole('button', { name: 'OK' })"
    assert describe('role=button[name="OK"s]') == "getByRole('button', { name: 'OK', exact: true })"
    assert describe("role=checkbox[checked=mixed]") == "getByRole('checkbox', { checked: 'mixed' })"
    assert describe("role=heading[level=2]") == "getByRole('heading', { level: 2 })"
    assert describe("role=button[name=/o+k/]") == "getByRole('button', { name: /o+k/ })"
    assert "only supported for roles" in steps("role=button[checked]").steps[0].query.f["message"]
    assert 'Unknown attribute "foo"' in steps("role=button[foo=1]").steps[0].query.f["message"]
    assert describe('role=button[name*="O"]') == "getByRole('button', { name: 'O' })"
    assert "cannot use ^=" in steps('role=button[name^="O"]').steps[0].query.f["message"]


def test_a_capture_keeps_the_marked_part():
    c = steps("*css=article >> text=Read")
    assert len(c.steps) == 1
    assert c.steps[0].capture
    assert c.steps[0].filters[0].has is not None


def test_patterns_carry_their_javascript_flags():
    t = TextMatch(source="a", flags="i")
    assert t.wire(True) == {"re": ["a", "i"]}


# --- the session stream ---------------------------------------------------


def test_stream_lines_parse_into_events():
    lines = [
        "req 3 GET http://h/a.png type=image nav=0",
        "h Accept: image/*",
        "res 3 200 http://h/a.png OK",
        "h Content-Type: image/png",
        "h Set-Cookie: a=1",
        "h Set-Cookie: b=2",
        "fin 3 size=10",
        "page p_1 p_2 http://h/child.html",
        "dialog p_1 7 confirm " + base64.b64encode(b"hi").decode() + " ",
    ]
    ev = parse_stream(lines)
    assert ev[0][0] == "req" and ev[0][1]["id"] == 3 and ev[0][1]["kind"] == "image" and not ev[0][1]["nav"]
    assert ev[0][1]["headers"]["accept"] == "image/*"
    assert ev[1][0] == "res" and ev[1][1]["status"] == 200 and ev[1][1]["headers"]["set-cookie"] == "a=1, b=2"
    assert ev[2] == ("fin", {"id": 3})
    assert ev[3] == ("page", {"opener": "p_1", "page": "p_2", "url": "http://h/child.html"})
    assert ev[4][0] == "dialog" and ev[4][1]["id"] == 7 and ev[4][1]["kind"] == "confirm" and ev[4][1]["message"] == "hi"


def test_globs_become_patterns():
    assert glob_to_regex("**/nav-b.html") == "^.*/?nav-b\\.html$"
    assert glob_to_regex("http://h/*.{png,jpg}") == "^http://h/[^/]*\\.(png|jpg)$"
    assert glob_to_regex("index\\?hello") == "^index\\?hello$"


def test_url_matchers_take_globs_patterns_urls_and_predicates():
    def resolve(s):
        return f"http://h{s}"

    assert UrlMatcher("**/api/*", resolve).matches("http://h/api/items")
    assert not UrlMatcher("**/api/*", resolve).matches("http://h/api/a/b")
    assert UrlMatcher("/x", resolve).matches("http://h/x")
    assert UrlMatcher(re.compile("ITEMS$", re.I), resolve).matches("http://h/api/items")
    assert UrlMatcher(lambda u: u.endswith("/z"), resolve).matches("http://h/z")


# --- failure messages -----------------------------------------------------


def test_a_text_failure_reads_as_playwright_prints_it():
    spec = Spec("toHaveText", "expected", '"Saved"')
    last = Sample(found=True, received='"Saving"')
    msg = render("locator", "locator('#s')", spec, False, 5000, last, None, None)
    assert msg == (
        "expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\nReceived: \"Saving\"\n"
        "Timeout:  5000ms\n\nCall log:\n  - Expect \"toHaveText\" with timeout 5000ms\n  - waiting for locator('#s')\n"
        "    - unexpected value \"Saving\"\n"
    )


def test_a_missing_element_says_not_found():
    spec = Spec("toBeVisible", "", "visible")
    msg = render("locator", "locator('#x')", spec, False, 100, Sample(), None, None)
    assert "Expected: visible\nTimeout: 100ms\nError: element(s) not found" in msg


def test_list_diffs_mark_what_did_not_match():
    d = array_diff([TextMatch(text="a"), TextMatch(text="b")], ["a", "c"], [True, False])
    assert d == '- Expected  - 1\n+ Received  + 1\n\n  Array [\n    "a",\n-   "b",\n+   "c",\n  ]'


def test_errors_print_as_one_error_line():
    assert error_line(errors.Error("locator.x: Error: bad selector", errors.PAGE)) == ("Error: bad selector", False)
    assert error_line(errors.Error("Error: bad selector", errors.PAGE)) == ("Error: bad selector", True)
    assert error_line(errors.Error("Execution context was destroyed", errors.CONTEXT_DESTROYED)) == ("Error: Execution context was destroyed", False)


# --- images ---------------------------------------------------------------


def solid(w, h, px):
    return Image(w, h, bytes(px) * (w * h))


def test_png_round_trip_and_diff():
    a = solid(4, 2, [10, 20, 30, 255])
    back = decode_png(encode_png(a))
    assert (back.width, back.height) == (4, 2)
    assert back.rgba == a.rgba
    b = bytearray(a.rgba)
    b[0] = 200
    assert diff(a, Image(4, 2, bytes(b)), 0.2)[0] == 1
    # Within the threshold: 0.2 * 255 = 51.
    b[0] = 50
    assert diff(a, Image(4, 2, bytes(b)), 0.2)[0] == 0
