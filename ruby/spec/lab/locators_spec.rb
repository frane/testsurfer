# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/locators.spec.ts
RSpec.describe "lab: locators" do
  it "get_by_role with name, exact and substring" do
    page.goto("/locators/role-name.html")
    expect(page.get_by_role("button", name: "Save")).to have_count(2)
    expect(page.get_by_role("button", name: "Save", exact: true)).to have_text("Save")
    expect(page.get_by_role("link", name: "Save link")).to be_visible
    expect(page.get_by_role("heading", name: "Settings", level: 2)).to be_visible
  end

  it "get_by_label: for, wrapping, aria-labelledby" do
    page.goto("/locators/label-for.html")
    expect(page.get_by_label("Email")).to have_attribute("id", "e")
    expect(page.get_by_label("Name")).to have_attribute("id", "n")
    expect(page.get_by_label("Phone")).to have_attribute("id", "p")
  end

  it "aria-label names" do
    page.goto("/locators/aria-label.html")
    expect(page.get_by_role("button", name: "Close dialog")).to have_text("×")
    expect(page.get_by_label("Search the site")).to be_visible
  end

  it "get_by_placeholder" do
    page.goto("/locators/placeholder.html")
    page.get_by_placeholder("Your email").fill("a@b.co")
    expect(page.get_by_placeholder("Your email")).to have_value("a@b.co")
    expect(page.get_by_placeholder("Comment")).to be_editable
  end

  it "get_by_alt_text and get_by_title" do
    page.goto("/locators/alt-title.html")
    expect(page.get_by_alt_text("Company logo")).to be_attached
    expect(page.get_by_title("Due date")).to have_text("Fri")
  end

  it "get_by_test_id scopes a chain" do
    page.goto("/locators/test-id.html")
    expect(page.get_by_test_id("cart").get_by_role("button", name: "Remove")).to have_count(1)
  end

  it "get_by_text: substring, exact, regexp" do
    page.goto("/locators/text.html")
    expect(page.get_by_text("hello world")).to have_count(2)
    expect(page.get_by_text("Hello World", exact: true)).to have_count(1)
    expect(page.get_by_text(/total: \d+ items/i)).to be_visible
  end

  it "CSS pierces open shadow roots" do
    page.goto("/locators/css-shadow.html")
    expect(page.locator("button.inner")).to have_text("Inside shadow")
    expect(page.locator(".deep")).to have_text("Deep text")
    expect(page.get_by_role("button", name: "Inside shadow")).to be_visible
  end

  it "XPath" do
    page.goto("/locators/xpath.html")
    expect(page.locator("xpath=//li[@class=\"pick\"]")).to have_text("two")
    expect(page.locator("//li")).to have_count(3)
  end

  it "first, last, nth" do
    page.goto("/locators/nth.html")
    items = page.get_by_role("listitem")
    expect(items.first).to have_text("a")
    expect(items.last).to have_text("d")
    expect(items.nth(2)).to have_text("c")
  end

  it "filter by text, by child, visible" do
    page.goto("/locators/filter.html")
    rows = page.get_by_role("listitem")
    expect(rows.filter(has_text: "Banana").get_by_role("button")).to have_text("Buy")
    sold_out = page.get_by_role("button", name: "Sold out")
    expect(rows.filter(has: sold_out)).to contain_text("Cherry")
    expect(rows.filter(has_not_text: "Apple")).to have_count(2)
  end

  it "and, or" do
    page.goto("/locators/and-or.html")
    expect(page.get_by_role("button").and(page.locator(".primary"))).to have_text("Go")
    expect(page.get_by_role("button", name: "Go too").or(page.get_by_role("link"))).to have_count(2)
  end

  it "strict mode reports every match" do
    page.goto("/locators/strict.html")
    expect { page.get_by_role("button", name: "Delete").click(timeout: 1000) }
      .to raise_error(Testsurfer::StrictModeError, /strict mode violation/) { |e| expect(e.kind).to eq(:strict_mode) }
  end

  it "hidden elements are skipped by role, counted by CSS" do
    page.goto("/locators/hidden.html")
    expect(page.get_by_role("button")).to have_count(1)
    expect(page.locator("button")).to have_count(3)
    expect(page.locator("button:visible")).to have_text("Visible")
  end
end
