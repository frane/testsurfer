"""lab/tests/network.spec.ts"""

from lab_server import origin

from testsurfer import expect


def test_route_fulfill_with_json(page):
    page.route("**/api/items", lambda route: route.fulfill(json={"items": ["mocked"]}))
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name="Load").click()
    expect(page.get_by_role("listitem")).to_have_text(["mocked"])


def test_route_fetch_and_modify_the_response(page):
    def handle(route):
        res = route.fetch()
        body = res.json()
        body["items"].append("extra")
        route.fulfill(response=res, json=body)

    page.route("**/api/items", handle)
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name="Load").click()
    expect(page.get_by_role("listitem")).to_have_count(4)


def test_route_abort(page):
    page.route("**/api/items", lambda route: route.abort())
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name="Load").click()
    expect(page.locator("#err")).to_have_text("failed")


def test_route_continue_with_an_added_header(page):
    def handle(route, request):
        route.continue_(headers={**request.headers, "x-lab": "yes"})

    page.route("**/api/echo-headers", handle)
    page.goto("/network/headers.html")
    page.get_by_role("button", name="Send").click()
    expect(page.locator("#o")).to_have_text("yes")


def test_set_extra_http_headers(page):
    page.set_extra_http_headers({"x-lab": "extra"})
    page.goto("/network/headers.html")
    page.get_by_role("button", name="Send").click()
    expect(page.locator("#o")).to_have_text("extra")


def test_wait_for_response_and_request_events(page):
    page.goto("/network/fetcher.html")
    seen = []
    page.on("request", lambda r: seen.append(r.url))
    with page.expect_response("**/api/items") as info:
        page.get_by_role("button", name="Load").click()
    res = info.value
    assert res.status == 200
    assert res.json() == {"items": ["alpha", "bravo", "charlie"]}
    assert any(u.endswith("/api/items") for u in seen)


def test_a_routed_document(page):
    page.route("**/network/virtual.html", lambda route: route.fulfill(body="<h1>Made up</h1>", content_type="text/html"))
    page.goto("/network/virtual.html")
    expect(page.get_by_role("heading")).to_have_text("Made up")


def test_an_aborted_image(page):
    page.route("**/*.png", lambda route: route.abort())
    page.goto("/network/image.html")
    expect(page.locator("#o")).to_have_text("error")


def test_goto_follows_redirects_and_returns_the_final_response(page):
    res = page.goto("/redirect")
    assert res is not None, "a response"
    assert res.url.endswith("/network/landed.html"), res.url
    frm = res.request.redirected_from
    assert frm is not None, "a redirect led here"
    assert frm.url.endswith("/redirect-2"), frm.url
    expect(page.get_by_role("heading")).to_have_text("Landed")


def test_cookies_set_by_the_server_and_add_cookies(page, context):
    context.add_cookies([{"name": "pre", "value": "set", "url": f"{origin()}/"}])
    page.goto("/network/cookie.html")
    page.get_by_role("button", name="Cookie").click()
    expect(page.locator("#o")).to_contain_text("lab=1")
    expect(page.locator("#o")).to_contain_text("pre=set")
