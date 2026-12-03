"""lab/tests/context.spec.ts"""

from testsurfer import expect, expect_poll


def test_color_scheme_locale_timezone_and_user_agent_from_options(new_context):
    ctx = new_context(color_scheme="dark", locale="de-DE", timezone_id="Asia/Tokyo", user_agent="LabAgent/1.0")
    page = ctx.new_page()
    page.goto("/network/headers.html")
    assert page.evaluate("matchMedia('(prefers-color-scheme: dark)').matches") is True
    assert page.evaluate("navigator.language") == "de-DE"
    assert page.evaluate("(1234.5).toLocaleString()") == "1.234,5"
    assert page.evaluate("Intl.DateTimeFormat().resolvedOptions().timeZone") == "Asia/Tokyo"
    assert page.evaluate("new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()") == 9
    assert page.evaluate("new Date(2024, 0, 1, 9, 0).toISOString()") == "2024-01-01T00:00:00.000Z"
    assert page.evaluate("new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()") == -540
    assert page.evaluate("navigator.userAgent") == "LabAgent/1.0"
    sent = page.evaluate("fetch('/api/echo-headers').then(r => r.json())")
    assert sent["user-agent"] == "LabAgent/1.0"
    assert "de-DE" in sent.get("accept-language", ""), sent


def test_geolocation_with_a_granted_permission(new_context):
    ctx = new_context(geolocation={"latitude": 52.52, "longitude": 13.4}, permissions=["geolocation"])
    page = ctx.new_page()
    page.goto("/network/headers.html")
    here = "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))"
    assert page.evaluate(here) == [52.52, 13.4]
    ctx.set_geolocation({"latitude": 1.0, "longitude": 2.0})
    page.reload()
    assert page.evaluate(here)[0] == 1.0


def test_set_offline_fails_requests_and_flips_navigator_online(page, context):
    page.goto("/network/fetcher.html")
    context.set_offline(True)
    assert page.evaluate("navigator.onLine") is False
    assert page.evaluate("fetch('/api/items').then(() => 'ok', () => 'failed')") == "failed"
    context.set_offline(False)
    assert page.evaluate("navigator.onLine") is True
    assert page.evaluate("fetch('/api/items').then((r) => r.status)") == 200


def test_http_credentials_answer_a_basic_auth_challenge(new_context):
    page = new_context(http_credentials={"username": "lab", "password": "secret"}).new_page()
    page.goto("/basic-auth")
    expect(page.locator("#who")).to_have_text("signed in")


def test_java_script_enabled_false_runs_no_page_script(new_context):
    page = new_context(java_script_enabled=False).new_page()
    page.goto("/page/timer.html")
    page.wait_for_timeout(900)
    expect(page.locator("#o")).to_have_text("wait")


def test_expose_function_on_the_context_reaches_its_pages(page, context):
    context.expose_function("labAdd", lambda a, b: a + b)
    page.goto("/network/headers.html")
    assert page.evaluate("window.labAdd(2, 3)") == 5


def test_extra_http_headers_and_has_touch_from_options(new_context):
    page = new_context(extra_http_headers={"x-lab": "ctx"}, has_touch=True).new_page()
    page.goto("/network/headers.html")
    sent = page.evaluate("fetch('/api/echo-headers').then(r => r.json())")
    assert sent["x-lab"] == "ctx"
    assert page.evaluate("'ontouchstart' in window") is True


# --- mobile ---------------------------------------------------------------


def test_is_mobile_lays_a_page_without_a_viewport_tag_out_980_px_wide(new_context):
    page = new_context(is_mobile=True, has_touch=True).new_page()
    page.set_viewport_size({"width": 390, "height": 664})
    page.goto("/actions/click.html")
    expect_poll(lambda: page.evaluate("window.innerWidth")).to_equal(980)
    page.set_content(
        '<meta name="viewport" content="width=device-width"><button onclick="this.textContent=\'hit\'" style="margin-left:300px">go</button>'
    )
    expect_poll(lambda: page.evaluate("window.innerWidth")).to_equal(390)
    button = page.get_by_role("button")
    button.click()
    expect(button).to_have_text("hit")


def test_browser_version_and_connection(browser):
    assert browser.version != ""
    assert browser.is_connected()
