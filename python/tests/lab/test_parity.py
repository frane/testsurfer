"""lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's runner, not the browser API)"""

import base64

from lab_server import origin

from testsurfer import expect, expect_poll


def test_route_an_image_on_a_loopback_host(page):
    pixel = base64.b64decode("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7")
    page.route("**/parity/missing.png", lambda route: route.fulfill(body=pixel, content_type="image/gif"))
    with page.expect_request("**/parity/missing.png"):
        page.goto("/parity/image.html")
    expect(page.locator("#state")).to_have_text("loaded 1")


def test_mouse_wheel_is_a_trusted_wheel_that_scrolls_the_box(page):
    page.goto("/parity/wheel.html")
    page.mouse.move(150, 100)
    page.mouse.wheel(0, 300)
    expect(page.locator("#log")).to_have_text("trusted down")
    expect_poll(lambda: page.locator("#box").evaluate("(b) => b.scrollTop") > 0).to_equal(True)
    assert page.evaluate("window.scrollY") == 0


def test_page_request_shares_the_context_cookies_both_ways(page, context):
    page.goto("/network/cookie.html")
    context.add_cookies([{"name": "from_test", "value": "1", "url": f"{origin()}/"}])
    echoed = page.request.get("/cookies").json()
    assert "from_test=1" in echoed["cookie"], echoed
    page.request.get("/set-cookie")
    names = [c["name"] for c in context.cookies()]
    assert "lab" in names, names
    assert "lab=1" in page.evaluate("document.cookie")


def test_cookies_clear_cookies_and_an_http_only_cookie(page, context):
    page.goto("/network/cookie.html")
    url = page.url
    context.add_cookies([{"name": "ho", "value": "x", "url": url, "httpOnly": True}, {"name": "js", "value": "y", "url": url}])
    jar = context.cookies(url)
    assert next(c for c in jar if c["name"] == "ho")["httpOnly"] is True
    assert "ho=" not in page.evaluate("document.cookie")
    context.clear_cookies(name="js")
    assert [c["name"] for c in context.cookies()] == ["ho"]
    context.clear_cookies()
    assert context.cookies() == []


def test_storage_state_carries_cookies_and_local_storage_to_a_new_context(page, context, new_context):
    page.goto("/page/storage.html")
    page.evaluate("localStorage.setItem('kept', 'yes')")
    context.add_cookies([{"name": "kept", "value": "yes", "url": page.url}])
    state = context.storage_state()
    p2 = new_context(storage_state=state).new_page()
    p2.goto(page.url)
    assert p2.evaluate("localStorage.getItem('kept')") == "yes"
    assert "kept=yes" in p2.evaluate("document.cookie")


def test_emulate_media_reaches_a_cross_origin_stylesheet(page):
    page.goto("/parity/media.html")

    def bg():
        return page.evaluate("getComputedStyle(document.body).backgroundColor")

    page.emulate_media(color_scheme="light")
    expect_poll(bg).to_equal("rgb(255, 255, 255)")
    page.emulate_media(color_scheme="dark")
    expect_poll(bg).to_equal("rgb(0, 0, 0)")


def test_emulate_media_contrast(page):
    page.goto("/parity/media.html")
    more = "matchMedia('(prefers-contrast: more)').matches"
    page.emulate_media(contrast="more")
    assert page.evaluate(more) is True
    page.emulate_media(contrast="no-preference")
    assert page.evaluate(more) is False


def test_a_response_the_service_worker_builds_is_reported(page):
    # A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
    port = origin().rsplit(":", 1)[1]
    page.goto(f"http://sw.localhost:{port}/parity/sw.html")
    expect(page.locator("#state")).to_have_text("ready")
    with page.expect_response("**/parity/built") as info:
        assert page.evaluate("window.ask()") == "from the worker"
    r = info.value
    assert r.from_service_worker
    assert r.text() == "from the worker"
