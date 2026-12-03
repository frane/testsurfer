package lab

// lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's
// runner, not the browser API)

import (
	"encoding/base64"
	"slices"
	"strings"
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func TestRouteAnImageOnALoopbackHost(t *testing.T) {
	_, page := start(t)
	pixel := must[[]byte](t)(base64.StdEncoding.DecodeString("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7"))
	ok(t, page.Route("**/parity/missing.png", func(r *ts.Route) error {
		return r.Fulfill(ts.Fulfill{Body: pixel, ContentType: "image/gif"})
	}))
	seen := page.WaitForRequest("**/parity/missing.png")
	nav(t, page, "/parity/image.html")
	must[*ts.Request](t)(seen.Wait())
	ok(t, expect(page.Locator("#state")).ToHaveText("loaded 1"))
}

func TestMouseWheelIsATrustedWheelThatScrollsTheBox(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/parity/wheel.html")
	ok(t, page.Mouse().Move(150, 100))
	ok(t, page.Mouse().Wheel(0, 300))
	ok(t, expect(page.Locator("#log")).ToHaveText("trusted down"))
	scrolled := func() (bool, error) {
		top, err := ts.As[float64](page.Locator("#box").Evaluate("(b) => b.scrollTop"))
		return top > 0, err
	}
	ok(t, ts.ExpectPoll(scrolled).ToEqual(true))
	equal(t, eval[float64](t, page, "window.scrollY"), 0.0)
}

func cookieNames(cookies []ts.Cookie) []string {
	out := []string{}
	for _, c := range cookies {
		out = append(out, c.Name)
	}
	return out
}

func TestPageRequestSharesTheContextCookiesBothWays(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/network/cookie.html")
	ok(t, l.context.AddCookies(ts.CookieFor("from_test", "1", origin+"/")))
	echoed := must[any](t)(must[*ts.APIResponse](t)(page.Request().Get("/cookies")).JSON()).(map[string]any)
	if c, _ := echoed["cookie"].(string); !strings.Contains(c, "from_test=1") {
		t.Fatal(echoed)
	}
	must[*ts.APIResponse](t)(page.Request().Get("/set-cookie"))
	names := cookieNames(must[[]ts.Cookie](t)(l.context.Cookies()))
	if !slices.Contains(names, "lab") {
		t.Fatal(names)
	}
	if !strings.Contains(eval[string](t, page, "document.cookie"), "lab=1") {
		t.Fatal("lab=1 is not in document.cookie")
	}
}

func TestCookiesClearCookiesAndAnHTTPOnlyCookie(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/network/cookie.html")
	url := page.URL()
	ho := ts.CookieFor("ho", "x", url)
	ho.HTTPOnly = true
	ok(t, l.context.AddCookies(ho, ts.CookieFor("js", "y", url)))
	jar := must[[]ts.Cookie](t)(l.context.Cookies(url))
	i := slices.IndexFunc(jar, func(c ts.Cookie) bool { return c.Name == "ho" })
	if i < 0 || !jar[i].HTTPOnly {
		t.Fatal(jar)
	}
	if strings.Contains(eval[string](t, page, "document.cookie"), "ho=") {
		t.Fatal("an HttpOnly cookie reached document.cookie")
	}
	ok(t, l.context.ClearCookies(ts.CookieFilter{Name: "js"}))
	equal(t, cookieNames(must[[]ts.Cookie](t)(l.context.Cookies())), []string{"ho"})
	ok(t, l.context.ClearCookies())
	equal(t, len(must[[]ts.Cookie](t)(l.context.Cookies())), 0)
}

func TestStorageStateCarriesCookiesAndLocalStorageToANewContext(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/page/storage.html")
	must[any](t)(page.Evaluate("localStorage.setItem('kept', 'yes')"))
	ok(t, l.context.AddCookies(ts.CookieFor("kept", "yes", page.URL())))
	state := must[*ts.StorageState](t)(l.context.StorageState())
	next := must[*ts.BrowserContext](t)(l.browser.NewContext(ts.ContextOptions{StorageState: state}))
	p2 := must[*ts.Page](t)(next.NewPage())
	nav(t, p2, page.URL())
	equal(t, eval[string](t, p2, "localStorage.getItem('kept')"), "yes")
	if !strings.Contains(eval[string](t, p2, "document.cookie"), "kept=yes") {
		t.Fatal("kept=yes is not in document.cookie")
	}
	ok(t, next.Close())
}

func TestEmulateMediaReachesACrossOriginStylesheet(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/parity/media.html")
	bg := func() (string, error) {
		return ts.As[string](page.Evaluate("getComputedStyle(document.body).backgroundColor"))
	}
	ok(t, page.EmulateMedia(ts.Media{ColorScheme: "light"}))
	ok(t, ts.ExpectPoll(bg).ToEqual("rgb(255, 255, 255)"))
	ok(t, page.EmulateMedia(ts.Media{ColorScheme: "dark"}))
	ok(t, ts.ExpectPoll(bg).ToEqual("rgb(0, 0, 0)"))
}

func TestEmulateMediaContrast(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/parity/media.html")
	more := "matchMedia('(prefers-contrast: more)').matches"
	ok(t, page.EmulateMedia(ts.Media{Contrast: "more"}))
	equal(t, eval[bool](t, page, more), true)
	ok(t, page.EmulateMedia(ts.Media{Contrast: "no-preference"}))
	equal(t, eval[bool](t, page, more), false)
}

func TestAResponseTheServiceWorkerBuildsIsReported(t *testing.T) {
	_, page := start(t)
	// A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
	port := origin[strings.LastIndex(origin, ":")+1:]
	nav(t, page, "http://sw.localhost:"+port+"/parity/sw.html")
	ok(t, expect(page.Locator("#state")).ToHaveText("ready"))
	w := page.WaitForResponse("**/parity/built")
	equal(t, eval[string](t, page, "window.ask()"), "from the worker")
	r := must[*ts.Response](t)(w.Wait())
	equal(t, r.FromServiceWorker(), true)
	equal(t, must[string](t)(r.Text()), "from the worker")
}
