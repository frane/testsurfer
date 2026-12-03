"""lab/tests/page.spec.ts"""

import re
import struct

from testsurfer import expect, js

# --- keyboard -----------------------------------------------------------

# Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).


def test_tab_and_shift_tab_move_focus_between_fields(page):
    page.goto("/keyboard/tab-order.html")
    page.get_by_label("First").focus()
    page.keyboard.press("Tab")
    expect(page.get_by_label("Second")).to_be_focused()
    page.keyboard.press("Shift+Tab")
    expect(page.get_by_label("First")).to_be_focused()


def test_shortcuts_with_modifiers_escape(page):
    page.goto("/keyboard/shortcut.html")
    page.keyboard.press("ControlOrMeta+k")
    expect(page.locator("#o")).to_have_text("palette")
    page.keyboard.press("Escape")
    expect(page.locator("#o")).to_have_text("closed")


def test_backspace_and_select_all_editing(page):
    page.goto("/keyboard/editing.html")
    field = page.get_by_label("Text")
    field.fill("abcdef")
    field.press("Backspace")
    expect(field).to_have_value("abcde")
    page.keyboard.press("ControlOrMeta+a")
    page.keyboard.type("new")
    expect(field).to_have_value("new")


def test_arrow_keys_in_a_listbox(page):
    page.goto("/keyboard/arrows.html")
    page.get_by_role("listbox").focus()
    page.keyboard.press("ArrowDown")
    page.keyboard.press("ArrowDown")
    expect(page.get_by_role("option", name="Three")).to_have_attribute("aria-selected", "true")


# --- page ---------------------------------------------------------------


def test_evaluate_with_arguments_of_many_types(page):
    page.goto("/page/nav-b.html")
    r = page.evaluate(
        "({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
        {"d": js.date("2024-01-01T00:00:00.000Z"), "n": js.bigint("41"), "re": re.compile("x", re.IGNORECASE), "nested": {"a": [0, {"b": "ok"}]}},
    )
    # A BigInt comes back as its digits, a Date as its ISO string.
    assert r == {"year": 2024, "big": "42", "flags": "i", "deep": "ok", "back": "1970-01-01T00:00:00.000Z"}
    flags = page.evaluate("(r) => r.flags", js.regex("x", "gi"))
    assert flags == "gi"


def test_expose_function_and_add_init_script(page):
    page.expose_function("double", lambda n: n * 2)
    page.add_init_script("window.early = 'before page scripts';")
    page.goto("/page/nav-b.html")
    assert page.evaluate("window.early") == "before page scripts"
    assert page.evaluate("window.double(21)") == 42


def test_dialogs_confirm_and_prompt(page):
    page.goto("/page/dialogs.html")
    page.once("dialog", lambda d: d.accept())
    page.get_by_role("button", name="Confirm").click()
    expect(page.locator("#o")).to_have_text("yes")
    page.once("dialog", lambda d: d.accept("Ada"))
    page.get_by_role("button", name="Prompt").click()
    expect(page.locator("#o")).to_have_text("Ada")


def test_evaluate_handle_and_js_handle(page):
    page.goto("/page/nav-b.html")
    h = page.evaluate_handle("() => document.querySelector('h1')")
    assert h.evaluate("(el) => el.textContent") == "B"


def test_set_content_and_content(page):
    page.set_content("<main><p>Set from the test</p></main>")
    expect(page.get_by_text("Set from the test")).to_be_visible()
    assert "<main>" in page.content()


def test_back_forward_reload_wait_for_url(page):
    page.goto("/page/nav-a.html")
    page.get_by_role("link", name="To B").click()
    page.wait_for_url("**/nav-b.html")
    page.go_back()
    expect(page).to_have_url(re.compile(r"nav-a\.html$"))
    page.go_forward()
    expect(page).to_have_url(re.compile(r"nav-b\.html$"))
    page.reload()
    expect(page.get_by_role("heading")).to_have_text("B")


def test_wait_for_function(page):
    page.goto("/page/timer.html")
    page.wait_for_function("window.ready === true", timeout=10000)
    expect(page.locator("#o")).to_have_text("ready")


def test_screenshots_element_and_page(page):
    page.set_viewport_size({"width": 400, "height": 300})
    page.goto("/page/visual.html")
    dpr = page.evaluate("devicePixelRatio")

    def width(png):
        return struct.unpack(">I", png[16:20])[0]

    shot = page.locator("#box").screenshot()
    assert shot[1:4] == b"PNG"
    assert width(shot) == 120 * dpr
    full = page.screenshot()
    assert width(full) == 400 * dpr
    b = page.locator("#box").bounding_box()
    assert (b["width"], b["height"]) == (120, 80)


def test_each_test_starts_with_its_own_storage(page):
    page.goto("/page/storage.html")
    expect(page.locator("#o")).to_have_text("empty")
    page.get_by_role("button", name="Save").click()
    page.reload()
    expect(page.locator("#o")).to_have_text("had v")


def test_a_second_test_sees_none_of_the_first_ones_storage(page):
    page.goto("/page/storage.html")
    expect(page.locator("#o")).to_have_text("empty")


def test_a_second_page_in_the_same_context_shares_storage(page, context):
    page.goto("/page/storage.html")
    page.get_by_role("button", name="Save").click()
    other = context.new_page()
    other.goto("/page/storage.html")
    expect(other.locator("#o")).to_have_text("had v")


# --- pointer ------------------------------------------------------------


def test_mouse_click_at_coordinates_on_a_canvas(page):
    page.goto("/canvas/draw.html")
    b = page.locator("#c").bounding_box()
    page.mouse.click(b["x"] + 50, b["y"] + 40)
    expect(page.locator("#o")).to_have_attribute("data-click", re.compile(r"^(49|50|51),(39|40|41)$"))


def test_mouse_drag_draws_a_stroke(page):
    page.goto("/canvas/draw.html")
    b = page.locator("#c").bounding_box()
    page.mouse.move(b["x"] + 20, b["y"] + 20)
    page.mouse.down()
    page.mouse.move(b["x"] + 200, b["y"] + 150)
    page.mouse.up()
    expect(page.locator("#o")).to_have_text(re.compile(r"stroke \d+"))


def test_a_range_slider_by_keyboard(page):
    page.goto("/canvas/slider.html")
    page.get_by_label("Volume").focus()
    for _ in range(5):
        page.keyboard.press("ArrowRight")
    expect(page.locator("#o")).to_have_text("5")
