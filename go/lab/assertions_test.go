package lab

// lab/tests/assertions.spec.ts

import (
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func TestValueEnabledEditableCheckedEmpty(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/state.html")
	ok(t, expect(page.GetByLabel("Value")).ToHaveValue("preset"))
	ok(t, expect(page.GetByRole("button", role("Off"))).ToBeDisabled())
	ok(t, expect(page.GetByRole("button", role("On"))).ToBeEnabled())
	ok(t, expect(page.GetByLabel("Read only")).Not().ToBeEditable())
	ok(t, expect(page.GetByLabel("Box")).ToBeChecked())
	ok(t, expect(page.Locator("#e")).ToBeEmpty())
}

func TestAttributeClassCSSIdJSProperty(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/state.html")
	p := page.Locator("#cls")
	ok(t, expect(p).ToHaveAttribute("data-x", "1"))
	ok(t, expect(p).ToHaveClass(ts.Re(`\bb\b`)))
	ok(t, expect(p).ToContainClass("c"))
	ok(t, expect(p).ToHaveCSS("color", "rgb(255, 0, 0)"))
	ok(t, expect(p).ToHaveId("cls"))
	ok(t, expect(page.GetByLabel("Value")).ToHaveJSProperty("value", "preset"))
}

func TestToHaveTextWithArraysAndNormalizedWhitespace(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/text-list.html")
	items := page.GetByRole("listitem")
	ok(t, expect(items).ToHaveText([]string{"One", "Two", "Three"}))
	ok(t, expect(items).ToContainText([]string{"Tw"}))
	ok(t, expect(page.Locator("#ws")).ToHaveText("spaced out text"))
}

func TestPageTitleAndURL(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/title-url.html")
	ok(t, ts.ExpectPage(page).ToHaveTitle("Lab title"))
	ok(t, ts.ExpectPage(page).ToHaveURL(ts.Re("tab=2$")))
}

func TestToBeInViewport(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/viewport.html")
	ok(t, expect(page.Locator("#far")).Not().ToBeInViewport())
	ok(t, page.Locator("#far").ScrollIntoViewIfNeeded())
	ok(t, expect(page.Locator("#far")).ToBeInViewport())
}

func TestAccessibleNameDescriptionRole(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/a11y.html")
	button := page.GetByRole("button")
	ok(t, expect(button).ToHaveAccessibleName("Pay"))
	ok(t, expect(button).ToHaveAccessibleDescription("Charges your card"))
	ok(t, expect(page.Locator("nav")).ToHaveRole("navigation"))
}

func TestToMatchAriaSnapshot(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/a11y.html")
	ok(t, expect(page.Locator("body")).ToMatchAriaSnapshot(`
      - button "Pay"
      - navigation "Main":
        - link "Home"
    `))
}

func TestExpectPollAndSoftAssertions(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/state.html")
	ok(t, ts.ExpectPoll(page.Title).ToEqual("state"))
	// expect.soft(1 + 1).toBe(2): a plain value check in Go.
	if 1+1 != 2 {
		t.Error("1 + 1 != 2")
	}
}

func TestAFailedAssertionNamesTheLocatorAndTheValue(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/assertions/state.html")
	err := expect(page.GetByLabel("Value")).WithTimeout(300 * time.Millisecond).ToHaveValue("other")
	if !ts.IsKind(err, ts.KindAssertion) {
		t.Fatalf("want an assertion error, got %v", err)
	}
	if !strings.Contains(err.Error(), "toHaveValue") || !strings.Contains(err.Error(), "preset") {
		t.Fatal(err)
	}
}

// --- dynamic pages ------------------------------------------------------

func TestAnElementThatAppearsLater(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/appears.html")
	ok(t, page.GetByRole("button", role("Late button")).Click())
	ok(t, expect(page.Locator("#o")).ToHaveText("loaded"))
}

func TestClicksLandWhileTheElementIsReRendered(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/rerender.html")
	ok(t, page.GetByRole("button", ts.ByRole{Name: ts.Re("Again")}).Click())
	if hits := eval[int](t, page, "window.hits"); hits != 1 {
		t.Fatalf("hits = %d, want 1", hits)
	}
}

func TestAListThatGrows(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/list-load.html")
	items := page.GetByRole("listitem")
	ok(t, expect(items).ToHaveCount(5))
	ok(t, page.GetByRole("button", role("Load more")).Click())
	ok(t, expect(items).ToHaveCount(10))
}

func TestDebouncedSearchResults(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/debounce.html")
	ok(t, page.GetByLabel("Search").PressSequentially("lab"))
	ok(t, expect(page.GetByRole("listitem")).ToHaveText("result for lab"))
}

func TestClientSideRouting(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/spa.html")
	ok(t, page.GetByRole("link", role("About")).Click())
	ok(t, ts.ExpectPage(page).ToHaveURL(ts.Re("p=about")))
	ok(t, expect(page.GetByRole("main")).ToHaveText("About page"))
}

func TestContentFromFetch(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/fetch-render.html")
	ok(t, page.GetByRole("button", role("Fetch")).Click())
	ok(t, expect(page.GetByRole("listitem")).ToHaveText([]string{"alpha", "bravo", "charlie"}))
}

func TestWaitForDetached(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/dynamic/detach.html")
	ok(t, page.Locator("#b").WaitFor(ts.WaitForOptions{State: "detached"}))
	ok(t, expect(page.Locator("#b")).ToHaveCount(0))
}
