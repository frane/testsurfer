package lab

// lab/tests/locators.spec.ts

import (
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func TestGetByRoleWithNameExactAndSubstring(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/role-name.html")
	ok(t, expect(page.GetByRole("button", role("Save"))).ToHaveCount(2))
	ok(t, expect(page.GetByRole("button", ts.ByRole{Name: "Save", Exact: ts.Bool(true)})).ToHaveText("Save"))
	ok(t, expect(page.GetByRole("link", role("Save link"))).ToBeVisible())
	ok(t, expect(page.GetByRole("heading", ts.ByRole{Name: "Settings", Level: ts.Int(2)})).ToBeVisible())
}

func TestGetByLabelForWrappingAriaLabelledby(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/label-for.html")
	ok(t, expect(page.GetByLabel("Email")).ToHaveAttribute("id", "e"))
	ok(t, expect(page.GetByLabel("Name")).ToHaveAttribute("id", "n"))
	ok(t, expect(page.GetByLabel("Phone")).ToHaveAttribute("id", "p"))
}

func TestAriaLabelNames(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/aria-label.html")
	ok(t, expect(page.GetByRole("button", role("Close dialog"))).ToHaveText("×"))
	ok(t, expect(page.GetByLabel("Search the site")).ToBeVisible())
}

func TestGetByPlaceholder(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/placeholder.html")
	ok(t, page.GetByPlaceholder("Your email").Fill("a@b.co"))
	ok(t, expect(page.GetByPlaceholder("Your email")).ToHaveValue("a@b.co"))
	ok(t, expect(page.GetByPlaceholder("Comment")).ToBeEditable())
}

func TestGetByAltTextAndGetByTitle(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/alt-title.html")
	ok(t, expect(page.GetByAltText("Company logo")).ToBeAttached())
	ok(t, expect(page.GetByTitle("Due date")).ToHaveText("Fri"))
}

func TestGetByTestIdScopesAChain(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/test-id.html")
	ok(t, expect(page.GetByTestId("cart").GetByRole("button", role("Remove"))).ToHaveCount(1))
}

func TestGetByTextSubstringExactRegexp(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/text.html")
	ok(t, expect(page.GetByText("hello world")).ToHaveCount(2))
	ok(t, expect(page.GetByText("Hello World", ts.TextOptions{Exact: true})).ToHaveCount(1))
	ok(t, expect(page.GetByText(ts.ReFlags(`total: \d+ items`, "i"))).ToBeVisible())
}

func TestCSSPiercesOpenShadowRoots(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/css-shadow.html")
	ok(t, expect(page.Locator("button.inner")).ToHaveText("Inside shadow"))
	ok(t, expect(page.Locator(".deep")).ToHaveText("Deep text"))
	ok(t, expect(page.GetByRole("button", role("Inside shadow"))).ToBeVisible())
}

func TestXPath(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/xpath.html")
	ok(t, expect(page.Locator(`xpath=//li[@class="pick"]`)).ToHaveText("two"))
	ok(t, expect(page.Locator("//li")).ToHaveCount(3))
}

func TestFirstLastNth(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/nth.html")
	items := page.GetByRole("listitem")
	ok(t, expect(items.First()).ToHaveText("a"))
	ok(t, expect(items.Last()).ToHaveText("d"))
	ok(t, expect(items.Nth(2)).ToHaveText("c"))
}

func TestFilterByTextByChildVisible(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/filter.html")
	rows := page.GetByRole("listitem")
	ok(t, expect(rows.Filter(ts.Filter{HasText: "Banana"}).GetByRole("button")).ToHaveText("Buy"))
	soldOut := page.GetByRole("button", role("Sold out"))
	ok(t, expect(rows.Filter(ts.Filter{Has: soldOut})).ToContainText("Cherry"))
	ok(t, expect(rows.Filter(ts.Filter{HasNotText: "Apple"})).ToHaveCount(2))
}

func TestAndOr(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/and-or.html")
	ok(t, expect(page.GetByRole("button").And(page.Locator(".primary"))).ToHaveText("Go"))
	ok(t, expect(page.GetByRole("button", role("Go too")).Or(page.GetByRole("link"))).ToHaveCount(2))
}

func TestStrictModeReportsEveryMatch(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/strict.html")
	err := page.GetByRole("button", role("Delete")).Click(ts.ClickOptions{Timeout: time.Second})
	if !ts.IsKind(err, ts.KindStrictMode) {
		t.Fatalf("want a strict mode error, got %v", err)
	}
	if !strings.Contains(err.Error(), "strict mode violation") {
		t.Fatal(err)
	}
}

func TestHiddenElementsAreSkippedByRoleCountedByCSS(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/locators/hidden.html")
	ok(t, expect(page.GetByRole("button")).ToHaveCount(1))
	ok(t, expect(page.Locator("button")).ToHaveCount(3))
	ok(t, expect(page.Locator("button:visible")).ToHaveText("Visible"))
}
