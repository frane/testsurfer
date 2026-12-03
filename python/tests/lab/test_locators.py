"""lab/tests/locators.spec.ts"""

import re

import pytest

from testsurfer import STRICT_MODE, Error, expect


def test_get_by_role_with_name_exact_and_substring(page):
    page.goto("/locators/role-name.html")
    expect(page.get_by_role("button", name="Save")).to_have_count(2)
    expect(page.get_by_role("button", name="Save", exact=True)).to_have_text("Save")
    expect(page.get_by_role("link", name="Save link")).to_be_visible()
    expect(page.get_by_role("heading", name="Settings", level=2)).to_be_visible()


def test_get_by_label_for_wrapping_aria_labelledby(page):
    page.goto("/locators/label-for.html")
    expect(page.get_by_label("Email")).to_have_attribute("id", "e")
    expect(page.get_by_label("Name")).to_have_attribute("id", "n")
    expect(page.get_by_label("Phone")).to_have_attribute("id", "p")


def test_aria_label_names(page):
    page.goto("/locators/aria-label.html")
    expect(page.get_by_role("button", name="Close dialog")).to_have_text("×")
    expect(page.get_by_label("Search the site")).to_be_visible()


def test_get_by_placeholder(page):
    page.goto("/locators/placeholder.html")
    page.get_by_placeholder("Your email").fill("a@b.co")
    expect(page.get_by_placeholder("Your email")).to_have_value("a@b.co")
    expect(page.get_by_placeholder("Comment")).to_be_editable()


def test_get_by_alt_text_and_get_by_title(page):
    page.goto("/locators/alt-title.html")
    expect(page.get_by_alt_text("Company logo")).to_be_attached()
    expect(page.get_by_title("Due date")).to_have_text("Fri")


def test_get_by_test_id_scopes_a_chain(page):
    page.goto("/locators/test-id.html")
    expect(page.get_by_test_id("cart").get_by_role("button", name="Remove")).to_have_count(1)


def test_get_by_text_substring_exact_regexp(page):
    page.goto("/locators/text.html")
    expect(page.get_by_text("hello world")).to_have_count(2)
    expect(page.get_by_text("Hello World", exact=True)).to_have_count(1)
    expect(page.get_by_text(re.compile(r"total: \d+ items", re.IGNORECASE))).to_be_visible()


def test_css_pierces_open_shadow_roots(page):
    page.goto("/locators/css-shadow.html")
    expect(page.locator("button.inner")).to_have_text("Inside shadow")
    expect(page.locator(".deep")).to_have_text("Deep text")
    expect(page.get_by_role("button", name="Inside shadow")).to_be_visible()


def test_xpath(page):
    page.goto("/locators/xpath.html")
    expect(page.locator('xpath=//li[@class="pick"]')).to_have_text("two")
    expect(page.locator("//li")).to_have_count(3)


def test_first_last_nth(page):
    page.goto("/locators/nth.html")
    items = page.get_by_role("listitem")
    expect(items.first).to_have_text("a")
    expect(items.last).to_have_text("d")
    expect(items.nth(2)).to_have_text("c")


def test_filter_by_text_by_child_visible(page):
    page.goto("/locators/filter.html")
    rows = page.get_by_role("listitem")
    expect(rows.filter(has_text="Banana").get_by_role("button")).to_have_text("Buy")
    sold_out = page.get_by_role("button", name="Sold out")
    expect(rows.filter(has=sold_out)).to_contain_text("Cherry")
    expect(rows.filter(has_not_text="Apple")).to_have_count(2)


def test_and_or(page):
    page.goto("/locators/and-or.html")
    expect(page.get_by_role("button").and_(page.locator(".primary"))).to_have_text("Go")
    expect(page.get_by_role("button", name="Go too").or_(page.get_by_role("link"))).to_have_count(2)


def test_strict_mode_reports_every_match(page):
    page.goto("/locators/strict.html")
    with pytest.raises(Error) as info:
        page.get_by_role("button", name="Delete").click(timeout=1000)
    assert info.value.kind == STRICT_MODE
    assert "strict mode violation" in str(info.value), str(info.value)


def test_hidden_elements_are_skipped_by_role_counted_by_css(page):
    page.goto("/locators/hidden.html")
    expect(page.get_by_role("button")).to_have_count(1)
    expect(page.locator("button")).to_have_count(3)
    expect(page.locator("button:visible")).to_have_text("Visible")
