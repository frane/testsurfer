package lab

// lab/tests/context.spec.ts

import (
	"reflect"
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func equal[T any](t *testing.T, got, want T) {
	t.Helper()
	if !reflect.DeepEqual(got, want) {
		t.Fatalf("got %#v, want %#v", got, want)
	}
}

func TestColorSchemeLocaleTimezoneAndUserAgentFromOptions(t *testing.T) {
	_, page := start(t, ts.ContextOptions{
		Media:      ts.Media{ColorScheme: "dark"},
		Locale:     "de-DE",
		TimezoneID: "Asia/Tokyo",
		UserAgent:  "LabAgent/1.0",
	})
	nav(t, page, "/network/headers.html")
	equal(t, eval[bool](t, page, "matchMedia('(prefers-color-scheme: dark)').matches"), true)
	equal(t, eval[string](t, page, "navigator.language"), "de-DE")
	equal(t, eval[string](t, page, "(1234.5).toLocaleString()"), "1.234,5")
	equal(t, eval[string](t, page, "Intl.DateTimeFormat().resolvedOptions().timeZone"), "Asia/Tokyo")
	equal(t, eval[int](t, page, "new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()"), 9)
	equal(t, eval[string](t, page, "new Date(2024, 0, 1, 9, 0).toISOString()"), "2024-01-01T00:00:00.000Z")
	equal(t, eval[int](t, page, "new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()"), -540)
	equal(t, eval[string](t, page, "navigator.userAgent"), "LabAgent/1.0")
	sent := eval[map[string]string](t, page, "fetch('/api/echo-headers').then(r => r.json())")
	equal(t, sent["user-agent"], "LabAgent/1.0")
	if !strings.Contains(sent["accept-language"], "de-DE") {
		t.Fatal(sent)
	}
}

func TestGeolocationWithAGrantedPermission(t *testing.T) {
	l, page := start(t, ts.ContextOptions{
		Geolocation: &ts.Geolocation{Latitude: 52.52, Longitude: 13.4},
		Permissions: []string{"geolocation"},
	})
	nav(t, page, "/network/headers.html")
	here := "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))"
	equal(t, eval[[]float64](t, page, here), []float64{52.52, 13.4})
	ok(t, l.context.SetGeolocation(&ts.Geolocation{Latitude: 1, Longitude: 2}))
	ok(t, page.Reload())
	equal(t, eval[[]float64](t, page, here)[0], 1.0)
}

func TestSetOfflineFailsRequestsAndFlipsNavigatorOnline(t *testing.T) {
	l, page := start(t)
	nav(t, page, "/network/fetcher.html")
	ok(t, l.context.SetOffline(true))
	equal(t, eval[bool](t, page, "navigator.onLine"), false)
	equal(t, eval[string](t, page, "fetch('/api/items').then(() => 'ok', () => 'failed')"), "failed")
	ok(t, l.context.SetOffline(false))
	equal(t, eval[bool](t, page, "navigator.onLine"), true)
	equal(t, eval[int](t, page, "fetch('/api/items').then((r) => r.status)"), 200)
}

func TestHTTPCredentialsAnswerABasicAuthChallenge(t *testing.T) {
	_, page := start(t, ts.ContextOptions{HTTPCredentials: &ts.HTTPCredentials{Username: "lab", Password: "secret"}})
	nav(t, page, "/basic-auth")
	ok(t, expect(page.Locator("#who")).ToHaveText("signed in"))
}

func TestJavaScriptEnabledFalseRunsNoPageScript(t *testing.T) {
	_, page := start(t, ts.ContextOptions{JavaScriptEnabled: ts.Bool(false)})
	nav(t, page, "/page/timer.html")
	page.WaitForTimeout(900 * time.Millisecond)
	ok(t, expect(page.Locator("#o")).ToHaveText("wait"))
}

func TestExposeFunctionOnTheContextReachesItsPages(t *testing.T) {
	l, page := start(t)
	ok(t, l.context.ExposeFunction("labAdd", func(args []any) (any, error) {
		n := func(i int) float64 {
			if i < len(args) {
				f, _ := args[i].(float64)
				return f
			}
			return 0
		}
		return n(0) + n(1), nil
	}))
	nav(t, page, "/network/headers.html")
	equal(t, eval[int](t, page, "window.labAdd(2, 3)"), 5)
}

func TestExtraHTTPHeadersAndHasTouchFromOptions(t *testing.T) {
	_, page := start(t, ts.ContextOptions{ExtraHTTPHeaders: map[string]string{"x-lab": "ctx"}, HasTouch: true})
	nav(t, page, "/network/headers.html")
	sent := eval[map[string]string](t, page, "fetch('/api/echo-headers').then(r => r.json())")
	equal(t, sent["x-lab"], "ctx")
	equal(t, eval[bool](t, page, "'ontouchstart' in window"), true)
}

// --- mobile ---------------------------------------------------------------

func TestIsMobileLaysAPageWithoutAViewportTagOut980PxWide(t *testing.T) {
	_, page := start(t, ts.ContextOptions{IsMobile: true, HasTouch: true})
	ok(t, page.SetViewportSize(390, 664))
	nav(t, page, "/actions/click.html")
	width := func() (int, error) { return ts.As[int](page.Evaluate("window.innerWidth")) }
	ok(t, ts.ExpectPoll(width).ToEqual(980))
	ok(t, page.SetContent(`<meta name="viewport" content="width=device-width"><button onclick="this.textContent='hit'" style="margin-left:300px">go</button>`))
	ok(t, ts.ExpectPoll(width).ToEqual(390))
	button := page.GetByRole("button")
	ok(t, button.Click())
	ok(t, expect(button).ToHaveText("hit"))
}

func TestBrowserVersionAndConnection(t *testing.T) {
	l, _ := start(t)
	if l.browser.Version() == "" {
		t.Fatal("no version")
	}
	equal(t, l.browser.IsConnected(), true)
}
