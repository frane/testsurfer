"""lab/tests/actions.spec.ts"""

from lab_server import temp_file

from testsurfer import expect


def test_click_is_a_trusted_event(page):
    page.goto("/actions/click.html")
    page.locator("#b").click()
    page.locator("#b").click()
    expect(page.locator("#b")).to_have_text("2")
    expect(page.locator("#trust")).to_have_text("trusted")


def test_dblclick(page):
    page.goto("/actions/dblclick.html")
    page.locator("#d").dblclick()
    expect(page.locator("#d")).to_have_text("double")


def test_right_click_opens_a_context_menu_handler(page):
    page.goto("/actions/right-click.html")
    page.locator("#t").click(button="right")
    expect(page.locator("#t")).to_have_text("menu 2")


def test_click_with_modifiers(page):
    page.goto("/actions/modifiers.html")
    page.locator("#a").click(modifiers=["Shift", "Alt"])
    expect(page.locator("#o")).to_have_text("shift+alt")


def test_hover_reveals_a_css_hover_menu(page):
    page.goto("/actions/hover-menu.html")
    sign_out = page.get_by_role("link", name="Sign out")
    expect(sign_out).to_be_hidden()
    page.get_by_text("Account").hover()
    expect(sign_out).to_be_visible()


def test_fill_fires_input_events(page):
    page.goto("/actions/fill.html")
    page.locator("#i").fill("hello")
    page.locator("#t").fill("line one\nline two")
    expect(page.locator("#out")).to_have_text("input:hello")
    expect(page.locator("#t")).to_have_value("line one\nline two")


def test_fill_and_type_into_contenteditable(page):
    page.goto("/actions/contenteditable.html")
    page.get_by_label("Editor").fill("Rich ")
    page.get_by_label("Editor").press_sequentially("text")
    expect(page.get_by_label("Editor")).to_have_text("Rich text")


def test_enter_submits_a_form(page):
    page.goto("/actions/press-enter.html")
    page.get_by_label("Query").fill("lab")
    page.get_by_label("Query").press("Enter")
    expect(page.locator("#o")).to_have_text("submitted lab")


def test_check_uncheck_radio_switch(page):
    page.goto("/actions/check.html")
    page.get_by_label("Agree").check()
    expect(page.get_by_label("Agree")).to_be_checked()
    page.get_by_label("Agree").uncheck()
    expect(page.get_by_label("Agree")).not_to_be_checked()
    page.get_by_role("radio", name="Large").check()
    expect(page.get_by_role("radio", name="Small")).not_to_be_checked()
    page.get_by_role("switch", name="Dark mode").set_checked(True)
    expect(page.get_by_role("switch")).to_be_checked()


def test_select_option_by_label_value_several(page):
    page.goto("/actions/select.html")
    page.get_by_label("Color").select_option("Blue")
    expect(page.get_by_label("Color")).to_have_value("Blue")
    page.get_by_label("Color").select_option(value="g")
    expect(page.get_by_label("Color")).to_have_value("g")
    page.get_by_label("Tags").select_option(["a", "c"])
    expect(page.get_by_label("Tags")).to_have_values(["a", "c"])


def test_set_input_files_from_disk_and_from_a_buffer(page):
    page.goto("/actions/upload.html")
    file = temp_file("note.txt", b"hello")
    page.get_by_label("Files").set_input_files(file)
    expect(page.locator("#o")).to_have_text("note.txt:5")
    page.get_by_label("Files").set_input_files(
        [
            {"name": "a.json", "mimeType": "application/json", "buffer": b'{"a":1}'},
            {"name": "b.txt", "mimeType": "text/plain", "buffer": b"hi"},
        ]
    )
    expect(page.locator("#o")).to_have_text("a.json:7,b.txt:2")


def test_drag_to_fires_the_html5_drag_events(page):
    page.goto("/actions/drag.html")
    page.get_by_text("second").drag_to(page.locator("#drop"))
    expect(page.locator("#drop")).to_have_text("dropped y")


def test_click_waits_until_an_overlay_is_gone(page):
    page.goto("/actions/covered.html")
    page.get_by_role("button", name="Under").click()
    expect(page.get_by_role("button")).to_have_text("clicked")


def test_click_scrolls_inside_a_scroll_container(page):
    page.goto("/actions/scroll-container.html")
    page.get_by_role("button", name="Far away").click()
    expect(page.get_by_role("button")).to_have_text("reached")


def test_focus_and_blur(page):
    page.goto("/actions/focus-blur.html")
    page.get_by_label("A").focus()
    expect(page.locator("#o")).to_have_text("a focused")
    expect(page.get_by_label("A")).to_be_focused()
    page.get_by_label("A").blur()
    expect(page.locator("#o")).to_have_text("a blurred")


def test_click_waits_for_a_disabled_button_to_enable(page):
    page.goto("/actions/disabled-waits.html")
    page.get_by_role("button", name="Go").click()
    expect(page.get_by_role("button")).to_have_text("ran")
