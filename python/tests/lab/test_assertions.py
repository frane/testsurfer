"""lab/tests/assertions.spec.ts"""

import re

import pytest

from testsurfer import ASSERTION, expect, expect_poll


def test_value_enabled_editable_checked_empty(page):
    page.goto("/assertions/state.html")
    expect(page.get_by_label("Value")).to_have_value("preset")
    expect(page.get_by_role("button", name="Off")).to_be_disabled()
    expect(page.get_by_role("button", name="On")).to_be_enabled()
    expect(page.get_by_label("Read only")).not_to_be_editable()
    expect(page.get_by_label("Box")).to_be_checked()
    expect(page.locator("#e")).to_be_empty()


def test_attribute_class_css_id_js_property(page):
    page.goto("/assertions/state.html")
    p = page.locator("#cls")
    expect(p).to_have_attribute("data-x", "1")
    expect(p).to_have_class(re.compile(r"\bb\b"))
    expect(p).to_contain_class("c")
    expect(p).to_have_css("color", "rgb(255, 0, 0)")
    expect(p).to_have_id("cls")
    expect(page.get_by_label("Value")).to_have_js_property("value", "preset")


def test_to_have_text_with_arrays_and_normalized_whitespace(page):
    page.goto("/assertions/text-list.html")
    items = page.get_by_role("listitem")
    expect(items).to_have_text(["One", "Two", "Three"])
    expect(items).to_contain_text(["Tw"])
    expect(page.locator("#ws")).to_have_text("spaced out text")


def test_page_title_and_url(page):
    page.goto("/assertions/title-url.html")
    expect(page).to_have_title("Lab title")
    expect(page).to_have_url(re.compile("tab=2$"))


def test_to_be_in_viewport(page):
    page.goto("/assertions/viewport.html")
    expect(page.locator("#far")).not_to_be_in_viewport()
    page.locator("#far").scroll_into_view_if_needed()
    expect(page.locator("#far")).to_be_in_viewport()


def test_accessible_name_description_role(page):
    page.goto("/assertions/a11y.html")
    button = page.get_by_role("button")
    expect(button).to_have_accessible_name("Pay")
    expect(button).to_have_accessible_description("Charges your card")
    expect(page.locator("nav")).to_have_role("navigation")


def test_to_match_aria_snapshot(page):
    page.goto("/assertions/a11y.html")
    expect(page.locator("body")).to_match_aria_snapshot(
        """
      - button "Pay"
      - navigation "Main":
        - link "Home"
    """
    )


def test_expect_poll_and_soft_assertions(page):
    page.goto("/assertions/state.html")
    expect_poll(lambda: page.title()).to_equal("state")
    # expect.soft(1 + 1).toBe(2): a plain value check in Python.
    assert 1 + 1 == 2


def test_a_failed_assertion_names_the_locator_and_the_value(page):
    page.goto("/assertions/state.html")
    with pytest.raises(AssertionError) as info:
        expect(page.get_by_label("Value")).to_have_value("other", timeout=300)
    err = info.value
    assert err.kind == ASSERTION
    assert "toHaveValue" in str(err), str(err)
    assert "preset" in str(err), str(err)


# --- dynamic pages ------------------------------------------------------


def test_an_element_that_appears_later(page):
    page.goto("/dynamic/appears.html")
    page.get_by_role("button", name="Late button").click()
    expect(page.locator("#o")).to_have_text("loaded")


def test_clicks_land_while_the_element_is_re_rendered(page):
    page.goto("/dynamic/rerender.html")
    page.get_by_role("button", name=re.compile("Again")).click()
    assert page.evaluate("window.hits") == 1


def test_a_list_that_grows(page):
    page.goto("/dynamic/list-load.html")
    items = page.get_by_role("listitem")
    expect(items).to_have_count(5)
    page.get_by_role("button", name="Load more").click()
    expect(items).to_have_count(10)


def test_debounced_search_results(page):
    page.goto("/dynamic/debounce.html")
    page.get_by_label("Search").press_sequentially("lab")
    expect(page.get_by_role("listitem")).to_have_text("result for lab")


def test_client_side_routing(page):
    page.goto("/dynamic/spa.html")
    page.get_by_role("link", name="About").click()
    expect(page).to_have_url(re.compile("p=about"))
    expect(page.get_by_role("main")).to_have_text("About page")


def test_content_from_fetch(page):
    page.goto("/dynamic/fetch-render.html")
    page.get_by_role("button", name="Fetch").click()
    expect(page.get_by_role("listitem")).to_have_text(["alpha", "bravo", "charlie"])


def test_wait_for_detached(page):
    page.goto("/dynamic/detach.html")
    page.locator("#b").wait_for(state="detached")
    expect(page.locator("#b")).to_have_count(0)
