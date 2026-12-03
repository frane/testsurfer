# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/assertions.spec.ts
RSpec.describe "lab: assertions" do
  it "value, enabled, editable, checked, empty" do
    page.goto("/assertions/state.html")
    expect(page.get_by_label("Value")).to have_value("preset")
    expect(page.get_by_role("button", name: "Off")).to be_disabled
    expect(page.get_by_role("button", name: "On")).to be_enabled
    expect(page.get_by_label("Read only")).not_to be_editable
    expect(page.get_by_label("Box")).to be_checked
    expect(page.locator("#e")).to be_empty
  end

  it "attribute, class, CSS, id, JS property" do
    page.goto("/assertions/state.html")
    p = page.locator("#cls")
    expect(p).to have_attribute("data-x", "1")
    expect(p).to have_class(/\bb\b/)
    expect(p).to contain_class("c")
    expect(p).to have_css("color", "rgb(255, 0, 0)")
    expect(p).to have_id("cls")
    expect(page.get_by_label("Value")).to have_js_property("value", "preset")
  end

  it "to_have_text with arrays and normalized whitespace" do
    page.goto("/assertions/text-list.html")
    items = page.get_by_role("listitem")
    expect(items).to have_text(%w[One Two Three])
    expect(items).to contain_text(["Tw"])
    expect(page.locator("#ws")).to have_text("spaced out text")
  end

  it "page title and URL" do
    page.goto("/assertions/title-url.html")
    expect(page).to have_title("Lab title")
    expect(page).to have_url(/tab=2$/)
  end

  it "to_be_in_viewport" do
    page.goto("/assertions/viewport.html")
    expect(page.locator("#far")).not_to be_in_viewport
    page.locator("#far").scroll_into_view_if_needed
    expect(page.locator("#far")).to be_in_viewport
  end

  it "accessible name, description, role" do
    page.goto("/assertions/a11y.html")
    button = page.get_by_role("button")
    expect(button).to have_accessible_name("Pay")
    expect(button).to have_accessible_description("Charges your card")
    expect(page.locator("nav")).to have_role("navigation")
  end

  it "to_match_aria_snapshot" do
    page.goto("/assertions/a11y.html")
    expect(page.locator("body")).to match_aria_snapshot(<<~YAML)
      - button "Pay"
      - navigation "Main":
        - link "Home"
    YAML
  end

  it "expect_poll and soft assertions" do
    page.goto("/assertions/state.html")
    Testsurfer.expect_poll { page.title }.to_equal("state")
    # expect.soft(1 + 1).toBe(2): RSpec's aggregate_failures is the soft form.
    aggregate_failures { expect(1 + 1).to eq(2) }
  end

  it "a failed assertion names the locator and the value" do
    page.goto("/assertions/state.html")
    expect { Testsurfer.expect(page.get_by_label("Value")).to_have_value("other", timeout: 300) }
      .to raise_error(Testsurfer::AssertionError) { |e|
        expect(e.kind).to eq(:assertion)
        expect(e.message).to include("toHaveValue")
        expect(e.message).to include("preset")
      }
  end

  # --- dynamic pages ------------------------------------------------------

  it "an element that appears later" do
    page.goto("/dynamic/appears.html")
    page.get_by_role("button", name: "Late button").click
    expect(page.locator("#o")).to have_text("loaded")
  end

  it "clicks land while the element is re-rendered" do
    page.goto("/dynamic/rerender.html")
    page.get_by_role("button", name: /Again/).click
    expect(page.evaluate("window.hits")).to eq(1)
  end

  it "a list that grows" do
    page.goto("/dynamic/list-load.html")
    items = page.get_by_role("listitem")
    expect(items).to have_count(5)
    page.get_by_role("button", name: "Load more").click
    expect(items).to have_count(10)
  end

  it "debounced search results" do
    page.goto("/dynamic/debounce.html")
    page.get_by_label("Search").press_sequentially("lab")
    expect(page.get_by_role("listitem")).to have_text("result for lab")
  end

  it "client-side routing" do
    page.goto("/dynamic/spa.html")
    page.get_by_role("link", name: "About").click
    expect(page).to have_url(/p=about/)
    expect(page.get_by_role("main")).to have_text("About page")
  end

  it "content from fetch" do
    page.goto("/dynamic/fetch-render.html")
    page.get_by_role("button", name: "Fetch").click
    expect(page.get_by_role("listitem")).to have_text(%w[alpha bravo charlie])
  end

  it "wait_for detached" do
    page.goto("/dynamic/detach.html")
    page.locator("#b").wait_for(state: "detached")
    expect(page.locator("#b")).to have_count(0)
  end
end
