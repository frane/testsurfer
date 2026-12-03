# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/actions.spec.ts
RSpec.describe "lab: actions" do
  it "click is a trusted event" do
    page.goto("/actions/click.html")
    page.locator("#b").click
    page.locator("#b").click
    expect(page.locator("#b")).to have_text("2")
    expect(page.locator("#trust")).to have_text("trusted")
  end

  it "dblclick" do
    page.goto("/actions/dblclick.html")
    page.locator("#d").dblclick
    expect(page.locator("#d")).to have_text("double")
  end

  it "right click opens a context menu handler" do
    page.goto("/actions/right-click.html")
    page.locator("#t").click(button: "right")
    expect(page.locator("#t")).to have_text("menu 2")
  end

  it "click with modifiers" do
    page.goto("/actions/modifiers.html")
    page.locator("#a").click(modifiers: %w[Shift Alt])
    expect(page.locator("#o")).to have_text("shift+alt")
  end

  it "hover reveals a CSS hover menu" do
    page.goto("/actions/hover-menu.html")
    sign_out = page.get_by_role("link", name: "Sign out")
    expect(sign_out).to be_hidden
    page.get_by_text("Account").hover
    expect(sign_out).to be_visible
  end

  it "fill fires input events" do
    page.goto("/actions/fill.html")
    page.locator("#i").fill("hello")
    page.locator("#t").fill("line one\nline two")
    expect(page.locator("#out")).to have_text("input:hello")
    expect(page.locator("#t")).to have_value("line one\nline two")
  end

  it "fill and type into contenteditable" do
    page.goto("/actions/contenteditable.html")
    page.get_by_label("Editor").fill("Rich ")
    page.get_by_label("Editor").press_sequentially("text")
    expect(page.get_by_label("Editor")).to have_text("Rich text")
  end

  it "Enter submits a form" do
    page.goto("/actions/press-enter.html")
    page.get_by_label("Query").fill("lab")
    page.get_by_label("Query").press("Enter")
    expect(page.locator("#o")).to have_text("submitted lab")
  end

  it "check, uncheck, radio, switch" do
    page.goto("/actions/check.html")
    page.get_by_label("Agree").check
    expect(page.get_by_label("Agree")).to be_checked
    page.get_by_label("Agree").uncheck
    expect(page.get_by_label("Agree")).not_to be_checked
    page.get_by_role("radio", name: "Large").check
    expect(page.get_by_role("radio", name: "Small")).not_to be_checked
    page.get_by_role("switch", name: "Dark mode").set_checked(true)
    expect(page.get_by_role("switch")).to be_checked
  end

  it "select_option by label, value, several" do
    page.goto("/actions/select.html")
    page.get_by_label("Color").select_option("Blue")
    expect(page.get_by_label("Color")).to have_value("Blue")
    page.get_by_label("Color").select_option(value: "g")
    expect(page.get_by_label("Color")).to have_value("g")
    page.get_by_label("Tags").select_option(%w[a c])
    expect(page.get_by_label("Tags")).to have_values(%w[a c])
  end

  it "set_input_files from disk and from a buffer" do
    page.goto("/actions/upload.html")
    file = temp_file("note.txt", "hello")
    page.get_by_label("Files").set_input_files(file)
    expect(page.locator("#o")).to have_text("note.txt:5")
    page.get_by_label("Files").set_input_files([
                                                 { name: "a.json", mime_type: "application/json", buffer: '{"a":1}' },
                                                 { name: "b.txt", mime_type: "text/plain", buffer: "hi" }
                                               ])
    expect(page.locator("#o")).to have_text("a.json:7,b.txt:2")
  end

  it "drag_to fires the HTML5 drag events" do
    page.goto("/actions/drag.html")
    page.get_by_text("second").drag_to(page.locator("#drop"))
    expect(page.locator("#drop")).to have_text("dropped y")
  end

  it "click waits until an overlay is gone" do
    page.goto("/actions/covered.html")
    page.get_by_role("button", name: "Under").click
    expect(page.get_by_role("button")).to have_text("clicked")
  end

  it "click scrolls inside a scroll container" do
    page.goto("/actions/scroll-container.html")
    page.get_by_role("button", name: "Far away").click
    expect(page.get_by_role("button")).to have_text("reached")
  end

  it "focus and blur" do
    page.goto("/actions/focus-blur.html")
    page.get_by_label("A").focus
    expect(page.locator("#o")).to have_text("a focused")
    expect(page.get_by_label("A")).to be_focused
    page.get_by_label("A").blur
    expect(page.locator("#o")).to have_text("a blurred")
  end

  it "click waits for a disabled button to enable" do
    page.goto("/actions/disabled-waits.html")
    page.get_by_role("button", name: "Go").click
    expect(page.get_by_role("button")).to have_text("ran")
  end
end
