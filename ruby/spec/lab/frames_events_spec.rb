# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/events.spec.ts
RSpec.describe "lab: events" do
  it "download from a link and from a blob" do
    page.goto("/page/download.html")
    d1 = page.expect_download { page.get_by_text("Download the report").click }
    expect(d1.suggested_filename).to eq("report.txt")
    expect(File.read(d1.path)).to eq("lab report")
    d2 = page.expect_download { page.get_by_role("button", name: "Save a blob").click }
    expect(d2.suggested_filename).to eq("made.txt")
    expect(File.read(d2.path)).to eq("made here")
  end

  it "load, domcontentloaded and framenavigated" do
    seen = Queue.new
    page.on("domcontentloaded") { seen << "dom" }
    page.on("load") { seen << "load" }
    page.on("framenavigated") { |url| seen << "nav #{url[%r{\A[a-z]+://[^/]+(/.*)\z}, 1]}" }
    page.goto("/page/nav-a.html")
    log = []
    Testsurfer.expect_poll(timeout: 5000) do
      log << seen.pop until seen.empty?
      log.include?("load") && log.include?("dom")
    end.to_equal(true)
    expect(log).to include("nav /page/nav-a.html")
  end
end

# lab/tests/frames-shadow-popups.spec.ts
RSpec.describe "lab: frames, popups and shadow DOM" do
  it "frame_locator into a same-origin iframe" do
    page.goto("/frames/same-origin.html")
    f = page.frame_locator("iframe[title=\"Inner\"]")
    f.get_by_label("Frame input").fill("lab")
    f.get_by_role("button", name: "Greet").click
    expect(f.locator("#o")).to have_text("hi lab")
  end

  it "nested iframes" do
    page.goto("/frames/nested.html")
    deep = page.frame_locator("iframe[title=\"Middle\"]").frame_locator("iframe[title=\"Deepest\"]")
    deep.get_by_role("button", name: "Greet").click
    expect(deep.locator("#o")).to have_text("hi ")
  end

  it "srcdoc iframe" do
    page.goto("/frames/srcdoc.html")
    f = page.frame_locator("iframe[title=\"Srcdoc\"]")
    f.get_by_role("button").click
    expect(f.get_by_role("button")).to have_text("pressed")
  end

  it "frames and frame.evaluate" do
    page.goto("/frames/same-origin.html")
    page.wait_for_load_state
    frame = page.frames.find { |f| f.url.end_with?("/frames/inner.html") }
    expect(frame).not_to be_nil
    expect(frame.evaluate("document.title")).to eq("inner")
  end

  it "a cross-origin iframe" do
    page.goto("/frames/cross-origin.html")
    f = page.frame_locator("iframe[title=\"Other origin\"]")
    f.get_by_label("Frame input").fill("x")
    f.get_by_role("button", name: "Greet").click
    expect(f.locator("#o")).to have_text("hi x")
  end

  # --- popups -------------------------------------------------------------

  it "window.open gives a popup with an opener" do
    page.goto("/popups/opener.html")
    popup = page.expect_popup { page.get_by_role("button", name: "Open window").click }
    popup.wait_for_load_state
    expect(popup.get_by_role("heading")).to have_text("Child window")
    expect(popup.locator("#o")).to have_text("has opener")
    expect(popup.opener).to equal(page)
  end

  it "target=_blank opens a new page in the context" do
    page.goto("/popups/opener.html")
    child = lab.context.expect_page { page.get_by_role("link", name: "New tab link").click }
    child.wait_for_load_state
    expect(child).to have_url(/child\.html$/)
    expect(page).to have_url(/opener\.html$/)
  end

  it "a popup that closes itself" do
    page.goto("/popups/opener.html")
    popup = page.expect_popup { page.get_by_role("button", name: "Open window").click }
    popup.wait_for_load_state
    popup.wait_for_close { popup.get_by_role("button", name: "Close me").click }
    expect(popup).to be_closed
  end

  it "slotted content and shadow buttons" do
    page.goto("/shadow/slots.html")
    expect(page.get_by_role("heading", name: "Slotted title")).to be_visible
    expect(page.get_by_role("button", name: "Card action")).to be_visible
  end

  it "a form inside a custom element" do
    page.goto("/shadow/form.html")
    page.get_by_label("User").fill("ada")
    page.get_by_role("button", name: "Sign in").click
    expect(page.get_by_text("hi ada")).to be_visible
  end
end
