"""lab/tests/frames-shadow-popups.spec.ts (frames, popups and shadow DOM)"""

import re

from testsurfer import expect


def test_frame_locator_into_a_same_origin_iframe(page):
    page.goto("/frames/same-origin.html")
    f = page.frame_locator('iframe[title="Inner"]')
    f.get_by_label("Frame input").fill("lab")
    f.get_by_role("button", name="Greet").click()
    expect(f.locator("#o")).to_have_text("hi lab")


def test_nested_iframes(page):
    page.goto("/frames/nested.html")
    deep = page.frame_locator('iframe[title="Middle"]').frame_locator('iframe[title="Deepest"]')
    deep.get_by_role("button", name="Greet").click()
    expect(deep.locator("#o")).to_have_text("hi ")


def test_srcdoc_iframe(page):
    page.goto("/frames/srcdoc.html")
    f = page.frame_locator('iframe[title="Srcdoc"]')
    f.get_by_role("button").click()
    expect(f.get_by_role("button")).to_have_text("pressed")


def test_frames_and_frame_evaluate(page):
    page.goto("/frames/same-origin.html")
    page.wait_for_load_state()
    frame = next((f for f in page.frames if f.url.endswith("/frames/inner.html")), None)
    assert frame is not None, "the inner frame is listed"
    assert frame.evaluate("document.title") == "inner"


def test_a_cross_origin_iframe(page):
    page.goto("/frames/cross-origin.html")
    f = page.frame_locator('iframe[title="Other origin"]')
    f.get_by_label("Frame input").fill("x")
    f.get_by_role("button", name="Greet").click()
    expect(f.locator("#o")).to_have_text("hi x")


# --- popups --------------------------------------------------------------


def test_window_open_gives_a_popup_with_an_opener(page):
    page.goto("/popups/opener.html")
    with page.expect_popup() as info:
        page.get_by_role("button", name="Open window").click()
    popup = info.value
    popup.wait_for_load_state()
    expect(popup.get_by_role("heading")).to_have_text("Child window")
    expect(popup.locator("#o")).to_have_text("has opener")
    assert popup.opener() is page, "the opener is the page"


def test_target_blank_opens_a_new_page_in_the_context(page, context):
    page.goto("/popups/opener.html")
    with context.expect_page() as info:
        page.get_by_role("link", name="New tab link").click()
    child = info.value
    child.wait_for_load_state()
    expect(child).to_have_url(re.compile(r"child\.html$"))
    expect(page).to_have_url(re.compile(r"opener\.html$"))


def test_a_popup_that_closes_itself(page):
    page.goto("/popups/opener.html")
    with page.expect_popup() as info:
        page.get_by_role("button", name="Open window").click()
    popup = info.value
    popup.wait_for_load_state()
    with popup.expect_event("close"):
        popup.get_by_role("button", name="Close me").click()
    assert popup.is_closed()


def test_slotted_content_and_shadow_buttons(page):
    page.goto("/shadow/slots.html")
    expect(page.get_by_role("heading", name="Slotted title")).to_be_visible()
    expect(page.get_by_role("button", name="Card action")).to_be_visible()


def test_a_form_inside_a_custom_element(page):
    page.goto("/shadow/form.html")
    page.get_by_label("User").fill("ada")
    page.get_by_role("button", name="Sign in").click()
    expect(page.get_by_text("hi ada")).to_be_visible()
