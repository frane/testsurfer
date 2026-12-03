package lab

// lab/tests/network.spec.ts

import (
	"slices"
	"strings"
	"sync"
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func TestRouteFulfillWithJSON(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/api/items", func(r *ts.Route) error {
		return r.Fulfill(ts.FulfillJSON(map[string]any{"items": []string{"mocked"}}))
	}))
	nav(t, page, "/network/fetcher.html")
	ok(t, page.GetByRole("button", role("Load")).Click())
	ok(t, expect(page.GetByRole("listitem")).ToHaveText([]string{"mocked"}))
}

func TestRouteFetchAndModifyTheResponse(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/api/items", func(r *ts.Route) error {
		res, err := r.Fetch()
		if err != nil {
			return err
		}
		v, err := res.JSON()
		if err != nil {
			return err
		}
		body := v.(map[string]any)
		body["items"] = append(body["items"].([]any), "extra")
		return r.Fulfill(ts.FulfillFrom(res).WithJSON(body))
	}))
	nav(t, page, "/network/fetcher.html")
	ok(t, page.GetByRole("button", role("Load")).Click())
	ok(t, expect(page.GetByRole("listitem")).ToHaveCount(4))
}

func TestRouteAbort(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/api/items", func(r *ts.Route) error { return r.Abort() }))
	nav(t, page, "/network/fetcher.html")
	ok(t, page.GetByRole("button", role("Load")).Click())
	ok(t, expect(page.Locator("#err")).ToHaveText("failed"))
}

func TestRouteContinueWithAnAddedHeader(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/api/echo-headers", func(r *ts.Route) error {
		headers := ts.Headers{}
		for k, v := range r.Request().Headers() {
			headers[k] = v
		}
		headers["x-lab"] = "yes"
		return r.Continue(ts.Overrides{Headers: headers})
	}))
	nav(t, page, "/network/headers.html")
	ok(t, page.GetByRole("button", role("Send")).Click())
	ok(t, expect(page.Locator("#o")).ToHaveText("yes"))
}

func TestSetExtraHTTPHeaders(t *testing.T) {
	_, page := start(t)
	ok(t, page.SetExtraHTTPHeaders(map[string]string{"x-lab": "extra"}))
	nav(t, page, "/network/headers.html")
	ok(t, page.GetByRole("button", role("Send")).Click())
	ok(t, expect(page.Locator("#o")).ToHaveText("extra"))
}

func TestWaitForResponseAndRequestEvents(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/network/fetcher.html")
	var mu sync.Mutex
	var seen []string
	page.On(func(e ts.Event) {
		if e.Name == "request" {
			mu.Lock()
			seen = append(seen, e.Request.URL())
			mu.Unlock()
		}
	})
	w := page.WaitForResponse("**/api/items")
	ok(t, page.GetByRole("button", role("Load")).Click())
	res := must[*ts.Response](t)(w.Wait())
	equal(t, res.Status(), 200)
	equal(t, must[any](t)(res.JSON()), any(map[string]any{"items": []any{"alpha", "bravo", "charlie"}}))
	mu.Lock()
	defer mu.Unlock()
	if !slices.ContainsFunc(seen, func(u string) bool { return strings.HasSuffix(u, "/api/items") }) {
		t.Fatal(seen)
	}
}

func TestARoutedDocument(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/network/virtual.html", func(r *ts.Route) error {
		return r.Fulfill(ts.Fulfill{Body: []byte("<h1>Made up</h1>"), ContentType: "text/html"})
	}))
	nav(t, page, "/network/virtual.html")
	ok(t, expect(page.GetByRole("heading")).ToHaveText("Made up"))
}

func TestAnAbortedImage(t *testing.T) {
	_, page := start(t)
	ok(t, page.Route("**/*.png", func(r *ts.Route) error { return r.Abort() }))
	nav(t, page, "/network/image.html")
	ok(t, expect(page.Locator("#o")).ToHaveText("error"))
}

func TestGotoFollowsRedirectsAndReturnsTheFinalResponse(t *testing.T) {
	_, page := start(t)
	res := nav(t, page, "/redirect")
	if res == nil {
		t.Fatal("no response")
	}
	if !strings.HasSuffix(res.URL(), "/network/landed.html") {
		t.Fatal(res.URL())
	}
	from := res.Request().RedirectedFrom()
	if from == nil || !strings.HasSuffix(from.URL(), "/redirect-2") {
		t.Fatalf("redirected from %v", from)
	}
	ok(t, expect(page.GetByRole("heading")).ToHaveText("Landed"))
}

func TestCookiesSetByTheServerAndAddCookies(t *testing.T) {
	l, page := start(t)
	ok(t, l.context.AddCookies(ts.CookieFor("pre", "set", origin+"/")))
	nav(t, page, "/network/cookie.html")
	ok(t, page.GetByRole("button", role("Cookie")).Click())
	ok(t, expect(page.Locator("#o")).ToContainText("lab=1"))
	ok(t, expect(page.Locator("#o")).ToContainText("pre=set"))
}
