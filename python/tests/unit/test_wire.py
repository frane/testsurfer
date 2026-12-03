"""The line protocol, checksums, and the pure helpers, without a daemon."""

import datetime as dt
import re

import pytest

from testsurfer import _errors as errors
from testsurfer._browser import _daemon_line
from testsurfer._clock import iso_millis, span_ms
from testsurfer._daemon import checksum_for
from testsurfer._page import fmt_coord, truthy
from testsurfer._urls import join_url, percent_decode, percent_encode
from testsurfer._serialize import decode, encode
from testsurfer._wire import Request, Response, parse_envelope, split_envelope_args

# --- requests -------------------------------------------------------------


def test_a_bare_primitive():
    assert Request("vs_view").encode() == "vs_view\n"


def test_args_with_spaces_are_quoted():
    assert Request("vs_act").arg("2").arg("fill").arg("with spaces").encode() == 'vs_act 2 fill "with spaces"\n'


def test_flags_go_out_sorted_by_name():
    r = Request("vs_capture").arg(7).flag("viewport", "mobile").flag("full-page")
    assert r.encode() == "vs_capture 7 --full-page --viewport=mobile\n"


def test_a_flag_value_with_spaces_is_quoted():
    assert Request("vs_session_open").flag("policy", "strict mode").encode() == 'vs_session_open --policy="strict mode"\n'


def test_an_empty_arg_is_quoted():
    assert Request("vs_x").arg("").encode() == 'vs_x ""\n'


def test_newlines_tabs_quotes_and_backslashes_are_escaped_onto_one_line():
    expr = 'a\tb /\\d+/ "q"\nnext'
    line = Request("vs_engine").arg("p_1").arg(expr).encode()
    assert line.count("\n") == 1
    assert line == 'vs_engine p_1 "a\\tb /\\\\d+/ \\"q\\"\\nnext"\n'


def test_a_json_body_survives_unquoted():
    assert Request("vs_locate").arg('{"op":"count"}').encode() == 'vs_locate {\\"op\\":\\"count\\"}\n'


# --- responses ------------------------------------------------------------


def test_envelopes_parse():
    assert parse_envelope("@0123456789abcdef") == ("ok", "0123456789abcdef")
    assert parse_envelope('! NOT_FOUND page=p_1 "two words"') == ("err", ("NOT_FOUND", ["page=p_1", "two words"]))
    with pytest.raises(errors.Error):
        parse_envelope("nonsense")


def test_envelope_args_keep_quoted_spans_whole():
    assert split_envelope_args(' A b "c d"  e') == ["A", "b", "c d", "e"]


def test_result_lines_split_from_what_follows():
    r = Response()
    r.body = ['result={"k":"ok"}', '+3@1 btn "Go"']
    assert r.result_line() == '{"k":"ok"}'
    assert r.after_result() == ['+3@1 btn "Go"']


def test_daemon_errors_carry_their_code():
    e = errors.daemon("NOT_FOUND", ["page=p_2"])
    assert e.kind == errors.DAEMON
    assert str(e) == "vibesurfer error: NOT_FOUND page=p_2"
    assert e.daemon_code == "NOT_FOUND"


def test_the_daemon_line_names_version_and_flags():
    body = ["daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate"]
    assert _daemon_line(body) == ("0.3.0", ["actDeltas", "locate"])


# --- checksums ------------------------------------------------------------


def test_checksums_are_read_by_asset_name():
    sums = f"{'a' * 64}  vs-v1-x.tar.gz\n{'B' * 64}  vs-v1-y.zip\n"
    assert checksum_for(sums, "vs-v1-y.zip") == "b" * 64
    assert checksum_for(sums, "vs-v1-x.tar.gz") == "a" * 64
    assert checksum_for(sums, "vs-v1-z.zip") is None


def test_a_short_checksum_does_not_count():
    assert checksum_for("abc  vs.zip\n", "vs.zip") is None


# --- values ---------------------------------------------------------------


def test_objects_round_trip_through_the_tagged_form():
    v = {"a": [1, "x", {"b": None}]}
    tagged = encode(v)
    assert tagged["$t"] == "o"
    assert decode(tagged) == v


def test_what_json_cannot_hold_comes_back_close():
    assert decode({"$t": "u"}) is None
    assert decode({"$t": "n", "v": "NaN"}) is None
    assert decode({"$t": "d", "v": "2026-01-02T03:04:05.000Z"}) == "2026-01-02T03:04:05.000Z"
    assert decode({"$t": "r", "v": ["a+", "gi"]}) == "/a+/gi"
    assert decode({"$t": "node", "v": "DIV"}) == {}
    assert decode({"$t": "map", "v": [["k", 1]]}) == {"k": 1}
    assert decode({"$t": "set", "v": [1, 2]}) == [1, 2]


def test_python_values_encode_as_javascript_ones():
    assert encode(float("nan")) == {"$t": "n", "v": "NaN"}
    assert encode(dt.datetime(2024, 1, 1, tzinfo=dt.timezone.utc)) == {"$t": "d", "v": "2024-01-01T00:00:00.000Z"}
    assert encode(re.compile("x", re.I)) == {"$t": "r", "v": ["x", "i"]}


# --- small helpers --------------------------------------------------------


def test_relative_urls_resolve_against_the_base():
    assert join_url("http://h:1", "/a") == "http://h:1/a"
    assert join_url("http://h:1/app/x.html", "y.html") == "http://h:1/app/y.html"
    assert join_url("http://h:1/app/", "?q=1") == "http://h:1/app/?q=1"


def test_data_urls_round_trip():
    html = "<p>a & b é</p>"
    assert percent_decode(percent_encode(html)) == html


def test_coordinates_print_as_the_rust_client_prints_them():
    assert fmt_coord(150.0) == "150"
    assert fmt_coord(10.256) == "10.26"


def test_truthiness_is_javascripts():
    assert [truthy(v) for v in (None, False, 0, "", float("nan"), 1, "x", [], {})] == [False] * 5 + [True] * 4


def test_iso_times_and_spans():
    assert iso_millis("2024-02-02T08:00:00Z") == 1_706_860_800_000
    assert iso_millis("2030-01-01T00:00:00Z") == 1_893_456_000_000
    assert iso_millis("2024-02-02T09:00:00+01:00") == 1_706_860_800_000
    assert span_ms("01:00:00") == 3_600_000
    assert span_ms("30") == 30_000
