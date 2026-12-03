package lab

// lab/tests/frames-shadow-popups.spec.ts (frames and shadow DOM)

import (
	"strings"
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func TestFrameLocatorIntoASameOriginIframe(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/frames/same-origin.html")
	f := page.FrameLocator(`iframe[title="Inner"]`)
	ok(t, f.GetByLabel("Frame input").Fill("lab"))
	ok(t, f.GetByRole("button", role("Greet")).Click())
	ok(t, expect(f.Locator("#o")).ToHaveText("hi lab"))
}

func TestNestedIframes(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/frames/nested.html")
	deep := page.FrameLocator(`iframe[title="Middle"]`).FrameLocator(`iframe[title="Deepest"]`)
	ok(t, deep.GetByRole("button", role("Greet")).Click())
	ok(t, expect(deep.Locator("#o")).ToHaveText("hi "))
}

func TestSrcdocIframe(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/frames/srcdoc.html")
	f := page.FrameLocator(`iframe[title="Srcdoc"]`)
	ok(t, f.GetByRole("button").Click())
	ok(t, expect(f.GetByRole("button")).ToHaveText("pressed"))
}

func TestFramesAndFrameEvaluate(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/frames/same-origin.html")
	ok(t, page.WaitForLoadState())
	frames := must[[]*ts.Frame](t)(page.Frames())
	var frame *ts.Frame
	for _, f := range frames {
		if strings.HasSuffix(f.URL(), "/frames/inner.html") {
			frame = f
		}
	}
	if frame == nil {
		t.Fatal("the inner frame is not listed")
	}
	equal(t, must[string](t)(ts.As[string](frame.Evaluate("document.title"))), "inner")
}

func TestACrossOriginIframe(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/frames/cross-origin.html")
	f := page.FrameLocator(`iframe[title="Other origin"]`)
	ok(t, f.GetByLabel("Frame input").Fill("x"))
	ok(t, f.GetByRole("button", role("Greet")).Click())
	ok(t, expect(f.Locator("#o")).ToHaveText("hi x"))
}

// --- popups --------------------------------------------------------------

func TestWindowOpenGivesAPopupWithAnOpener(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/popups/opener.html")
	w := page.WaitForPopup()
	ok(t, page.GetByRole("button", role("Open window")).Click())
	popup := must[*ts.Page](t)(w.Wait())
	ok(t, popup.WaitForLoadState())
	ok(t, expect(popup.GetByRole("heading")).ToHaveText("Child window"))
	ok(t, expect(popup.Locator("#o")).ToHaveText("has opener"))
	if popup.Opener() != page {
		t.Fatal("the opener is not the page")
	}
}

func TestTargetBlankOpensANewPageInTheContext(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/popups/opener.html")
	w := l.context.WaitForPage()
	ok(t, page.GetByRole("link", role("New tab link")).Click())
	child := must[*ts.Page](t)(w.Wait())
	ok(t, child.WaitForLoadState())
	ok(t, ts.ExpectPage(child).ToHaveURL(ts.Re(`child\.html$`)))
	ok(t, ts.ExpectPage(page).ToHaveURL(ts.Re(`opener\.html$`)))
}

func TestAPopupThatClosesItself(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/popups/opener.html")
	w := page.WaitForPopup()
	ok(t, page.GetByRole("button", role("Open window")).Click())
	popup := must[*ts.Page](t)(w.Wait())
	ok(t, popup.WaitForLoadState())
	closed := popup.WaitForClose()
	ok(t, popup.GetByRole("button", role("Close me")).Click())
	must[struct{}](t)(closed.Wait())
	if !popup.IsClosed() {
		t.Fatal("the popup is not closed")
	}
}

func TestSlottedContentAndShadowButtons(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/shadow/slots.html")
	ok(t, expect(page.GetByRole("heading", role("Slotted title"))).ToBeVisible())
	ok(t, expect(page.GetByRole("button", role("Card action"))).ToBeVisible())
}

func TestAFormInsideACustomElement(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/shadow/form.html")
	ok(t, page.GetByLabel("User").Fill("ada"))
	ok(t, page.GetByRole("button", role("Sign in")).Click())
	ok(t, expect(page.GetByText("hi ada")).ToBeVisible())
}
