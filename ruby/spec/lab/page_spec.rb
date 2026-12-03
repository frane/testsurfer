# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/page.spec.ts
RSpec.describe "lab: page" do
  # --- keyboard -----------------------------------------------------------

  # Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).
  it "Tab and Shift+Tab move focus between fields" do
    page.goto("/keyboard/tab-order.html")
    page.get_by_label("First").focus
    page.keyboard.press("Tab")
    expect(page.get_by_label("Second")).to be_focused
    page.keyboard.press("Shift+Tab")
    expect(page.get_by_label("First")).to be_focused
  end

  it "shortcuts with modifiers, Escape" do
    page.goto("/keyboard/shortcut.html")
    page.keyboard.press("ControlOrMeta+k")
    expect(page.locator("#o")).to have_text("palette")
    page.keyboard.press("Escape")
    expect(page.locator("#o")).to have_text("closed")
  end

  it "Backspace and select-all editing" do
    page.goto("/keyboard/editing.html")
    field = page.get_by_label("Text")
    field.fill("abcdef")
    field.press("Backspace")
    expect(field).to have_value("abcde")
    page.keyboard.press("ControlOrMeta+a")
    page.keyboard.type("new")
    expect(field).to have_value("new")
  end

  it "arrow keys in a listbox" do
    page.goto("/keyboard/arrows.html")
    page.get_by_role("listbox").focus
    page.keyboard.press("ArrowDown")
    page.keyboard.press("ArrowDown")
    expect(page.get_by_role("option", name: "Three")).to have_attribute("aria-selected", "true")
  end

  # --- page ---------------------------------------------------------------

  it "evaluate with arguments of many types" do
    page.goto("/page/nav-b.html")
    r = page.evaluate(
      "({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
      arg: { d: Time.utc(2024, 1, 1), n: Testsurfer::JS.bigint("41"), re: Testsurfer::JS.regex("x", "gi"), nested: { a: [0, { b: "ok" }] } }
    )
    # A BigInt comes back as its digits, a Date as its ISO string.
    expect(r).to eq({ "year" => 2024, "big" => "42", "flags" => "gi", "deep" => "ok", "back" => "1970-01-01T00:00:00.000Z" })
  end

  it "expose_function and add_init_script" do
    page.expose_function("double") { |n| n * 2 }
    page.add_init_script("window.early = 'before page scripts';")
    page.goto("/page/nav-b.html")
    expect(page.evaluate("window.early")).to eq("before page scripts")
    expect(page.evaluate("window.double(21)")).to eq(42)
  end

  it "dialogs: confirm and prompt" do
    page.goto("/page/dialogs.html")
    page.once("dialog", &:accept)
    page.get_by_role("button", name: "Confirm").click
    expect(page.locator("#o")).to have_text("yes")
    page.once("dialog") { |d| d.accept("Ada") }
    page.get_by_role("button", name: "Prompt").click
    expect(page.locator("#o")).to have_text("Ada")
  end

  it "evaluate_handle and JSHandle" do
    page.goto("/page/nav-b.html")
    h = page.evaluate_handle("() => document.querySelector('h1')")
    expect(h.evaluate("(el) => el.textContent")).to eq("B")
  end

  it "set_content and content" do
    page.set_content("<main><p>Set from the test</p></main>")
    expect(page.get_by_text("Set from the test")).to be_visible
    expect(page.content).to include("<main>")
  end

  it "back, forward, reload, wait_for_url" do
    page.goto("/page/nav-a.html")
    page.get_by_role("link", name: "To B").click
    page.wait_for_url("**/nav-b.html")
    page.go_back
    expect(page).to have_url(/nav-a\.html$/)
    page.go_forward
    expect(page).to have_url(/nav-b\.html$/)
    page.reload
    expect(page.get_by_role("heading")).to have_text("B")
  end

  it "wait_for_function" do
    page.goto("/page/timer.html")
    page.wait_for_function("window.ready === true", timeout: 10_000)
    expect(page.locator("#o")).to have_text("ready")
  end

  it "screenshots: element and page" do
    page.set_viewport_size(width: 400, height: 300)
    page.goto("/page/visual.html")
    dpr = page.evaluate("devicePixelRatio")
    width = ->(png) { png.byteslice(16, 4).unpack1("N") }
    shot = page.locator("#box").screenshot
    expect(shot.byteslice(1, 3)).to eq("PNG")
    expect(width.(shot)).to eq(120 * dpr)
    full = page.screenshot
    expect(width.(full)).to eq(400 * dpr)
    b = page.locator("#box").bounding_box
    expect([b["width"], b["height"]]).to eq([120, 80])
  end

  it "each test starts with its own storage" do
    page.goto("/page/storage.html")
    expect(page.locator("#o")).to have_text("empty")
    page.get_by_role("button", name: "Save").click
    page.reload
    expect(page.locator("#o")).to have_text("had v")
  end

  it "a second test sees none of the first one's storage" do
    page.goto("/page/storage.html")
    expect(page.locator("#o")).to have_text("empty")
  end

  it "a second page in the same context shares storage" do
    page.goto("/page/storage.html")
    page.get_by_role("button", name: "Save").click
    other = lab.context.new_page
    other.goto("/page/storage.html")
    expect(other.locator("#o")).to have_text("had v")
  end

  # --- pointer ------------------------------------------------------------

  it "mouse click at coordinates on a canvas" do
    page.goto("/canvas/draw.html")
    b = page.locator("#c").bounding_box
    page.mouse.click(b["x"] + 50, b["y"] + 40)
    expect(page.locator("#o")).to have_attribute("data-click", /^(49|50|51),(39|40|41)$/)
  end

  it "mouse drag draws a stroke" do
    page.goto("/canvas/draw.html")
    b = page.locator("#c").bounding_box
    page.mouse.move(b["x"] + 20, b["y"] + 20)
    page.mouse.down
    page.mouse.move(b["x"] + 200, b["y"] + 150)
    page.mouse.up
    expect(page.locator("#o")).to have_text(/stroke \d+/)
  end

  it "a range slider by keyboard" do
    page.goto("/canvas/slider.html")
    page.get_by_label("Volume").focus
    5.times { page.keyboard.press("ArrowRight") }
    expect(page.locator("#o")).to have_text("5")
  end
end
