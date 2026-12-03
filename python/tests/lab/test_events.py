"""lab/tests/events.spec.ts"""

from testsurfer import expect_poll


def test_download_from_a_link_and_from_a_blob(page):
    page.goto("/page/download.html")
    with page.expect_download() as d1_info:
        page.get_by_text("Download the report").click()
    d1 = d1_info.value
    assert d1.suggested_filename == "report.txt"
    with open(d1.path()) as f:
        assert f.read() == "lab report"
    with page.expect_download() as d2_info:
        page.get_by_role("button", name="Save a blob").click()
    d2 = d2_info.value
    assert d2.suggested_filename == "made.txt"
    with open(d2.path()) as f:
        assert f.read() == "made here"


def test_load_domcontentloaded_and_framenavigated(page):
    seen = []
    page.on("domcontentloaded", lambda _: seen.append("dom"))
    page.on("load", lambda _: seen.append("load"))
    page.on("framenavigated", lambda frame: seen.append("nav " + frame.url.split("://", 1)[1][frame.url.split("://", 1)[1].find("/"):]))
    page.goto("/page/nav-a.html")
    expect_poll(lambda: "load" in seen and "dom" in seen, timeout=5000).to_equal(True)
    assert "nav /page/nav-a.html" in seen, seen
