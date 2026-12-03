"""lab/tests/newer.spec.ts"""

import os
import shutil
import tempfile
import time

import pytest
from lab_server import origin

from testsurfer import Browser, Error, expect, expect_poll, request


def test_console_messages_page_errors_and_requests(page):
    page.goto("/page/nav-a.html")
    page.evaluate("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }")
    expect_poll(lambda: any(e.message == "boom" for e in page.page_errors())).to_equal(True)
    msgs = page.console_messages()
    assert any(m.text == "one" for m in msgs)
    assert next(m.type for m in msgs if m.text == "two") == "warning"
    page.evaluate("fetch('/api/items').then(() => null)")
    expect_poll(lambda: any(r.url.endswith("/api/items") for r in page.requests())).to_equal(True)


def test_page_local_storage_and_session_storage(page):
    page.goto("/page/storage.html")
    page.local_storage.set_item("k", "v")
    assert page.local_storage.get_item("k") == "v"
    assert page.evaluate("localStorage.getItem('k')") == "v"
    page.session_storage.set_item("s", "1")
    assert next(i["value"] for i in page.session_storage.items() if i["name"] == "s") == "1"
    page.local_storage.clear()
    assert page.local_storage.items() == []


def test_request_new_context_keeps_its_own_cookies():
    api = request.new_context(base_url=origin())
    try:
        api.get("/set-cookie")
        echoed = api.get("/cookies").json()
        assert "lab=1" in echoed["cookie"], echoed
        state = api.storage_state()
        assert any(c["name"] == "lab" for c in state["cookies"])
    finally:
        api.dispose()


def test_locator_normalize_and_locator_drop(page):
    page.goto("/page/dropzone.html")
    n = page.locator("#zone").normalize()
    expect(n).to_have_text("Drop here")
    page.locator("#zone").drop(files=[{"name": "n.txt", "mimeType": "text/plain", "buffer": b"hey"}], data={"text/plain": "plain"})
    expect(page.locator("#out")).to_have_text("n.txt:hey|plain")


def test_page_eval_reads_the_first_match_page_eval_all_of_them(page):
    page.set_content("<ul><li>a</li><li>b</li><li>c</li></ul>")
    assert page.eval_on_selector("li", "(e) => e.textContent") == "a"
    assert page.eval_on_selector_all("li", "(es) => es.map((e) => e.textContent).join('')") == "abc"
    with pytest.raises(Error) as info:
        page.eval_on_selector("p", "(e) => e.textContent")
    assert 'page.$eval: Failed to find element matching selector "p"' in str(info.value), str(info.value)


def test_chromium_only_apis_fail_as_on_playwright_webkit(page):
    with pytest.raises(Error) as info:
        page.pdf()
    assert "only supported" in str(info.value).lower(), str(info.value)


def test_launch_persistent_context_keeps_cookies_and_storage_in_its_directory():
    d = os.path.join(tempfile.gettempdir(), f"lab-profile-{os.getpid()}")
    shutil.rmtree(d, ignore_errors=True)
    url = f"{origin()}/page/storage.html"
    a = Browser.launch_persistent_context(d)
    p1 = a.new_page()
    p1.goto(url)
    p1.evaluate("localStorage.setItem('kept', 'yes')")
    later = int(time.time()) + 3600
    a.add_cookies([{"name": "kept", "value": "yes", "url": url, "expires": later}, {"name": "session", "value": "gone", "url": url}])
    a.close()
    b = Browser.launch_persistent_context(d)
    try:
        p2 = b.new_page()
        p2.goto(url)
        assert p2.evaluate("localStorage.getItem('kept')") == "yes"
        cookies = p2.evaluate("document.cookie")
        assert "kept=yes" in cookies, cookies
        assert "session=" not in cookies, cookies
    finally:
        b.close()
        shutil.rmtree(d, ignore_errors=True)
