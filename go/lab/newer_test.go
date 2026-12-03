package lab

// lab/tests/newer.spec.ts

import (
	"fmt"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func TestConsoleMessagesPageErrorsAndRequests(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-a.html")
	must[any](t)(page.Evaluate("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }"))
	ok(t, ts.ExpectPoll(func() (bool, error) {
		return slices.ContainsFunc(page.PageErrors(), func(e *ts.PageError) bool { return e.Message == "boom" }), nil
	}).ToEqual(true))
	msgs := page.ConsoleMessages()
	if !slices.ContainsFunc(msgs, func(m *ts.ConsoleMessage) bool { return m.Text() == "one" }) {
		t.Fatal("no console message one")
	}
	i := slices.IndexFunc(msgs, func(m *ts.ConsoleMessage) bool { return m.Text() == "two" })
	if i < 0 || msgs[i].Type() != "warning" {
		t.Fatal("no warning two")
	}
	must[any](t)(page.Evaluate("fetch('/api/items').then(() => null)"))
	ok(t, ts.ExpectPoll(func() (bool, error) {
		return slices.ContainsFunc(page.Requests(), func(r *ts.Request) bool { return strings.HasSuffix(r.URL(), "/api/items") }), nil
	}).ToEqual(true))
}

func TestPageLocalStorageAndSessionStorage(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/storage.html")
	ok(t, page.LocalStorage().SetItem("k", "v"))
	v, found, err := page.LocalStorage().GetItem("k")
	ok(t, err)
	if !found || v != "v" {
		t.Fatalf("got %q %v", v, found)
	}
	equal(t, eval[string](t, page, "localStorage.getItem('k')"), "v")
	ok(t, page.SessionStorage().SetItem("s", "1"))
	items := must[[]ts.NameValue](t)(page.SessionStorage().Items())
	if !slices.Contains(items, ts.NameValue{Name: "s", Value: "1"}) {
		t.Fatal(items)
	}
	ok(t, page.LocalStorage().Clear())
	equal(t, len(must[[]ts.NameValue](t)(page.LocalStorage().Items())), 0)
}

func TestRequestNewContextKeepsItsOwnCookies(t *testing.T) {
	t.Parallel()
	api := must[*ts.APIRequestContext](t)(ts.NewAPIRequestContext(ts.APIContextOptions{BaseURL: origin}))
	must[*ts.APIResponse](t)(api.Get("/set-cookie"))
	echoed := must[any](t)(must[*ts.APIResponse](t)(api.Get("/cookies")).JSON()).(map[string]any)
	if c, _ := echoed["cookie"].(string); !strings.Contains(c, "lab=1") {
		t.Fatal(echoed)
	}
	state := must[*ts.StorageState](t)(api.StorageState())
	if !slices.ContainsFunc(state.Cookies, func(c ts.Cookie) bool { return c.Name == "lab" }) {
		t.Fatal(state.Cookies)
	}
	ok(t, api.Dispose())
}

func TestLocatorNormalizeAndLocatorDrop(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/dropzone.html")
	n := must[*ts.Locator](t)(page.Locator("#zone").Normalize())
	ok(t, expect(n).ToHaveText("Drop here"))
	file := ts.InputFile{Name: "n.txt", MimeType: "text/plain", Buffer: []byte("hey")}
	ok(t, page.Locator("#zone").Drop([]ts.InputFile{file}, map[string]string{"text/plain": "plain"}))
	ok(t, expect(page.Locator("#out")).ToHaveText("n.txt:hey|plain"))
}

func TestPageEvalReadsTheFirstMatchPageEvalAllOfThem(t *testing.T) {
	_, page := start(t)
	ok(t, page.SetContent("<ul><li>a</li><li>b</li><li>c</li></ul>"))
	equal(t, must[any](t)(page.EvalOnSelector("li", "(e) => e.textContent")), any("a"))
	equal(t, must[any](t)(page.EvalOnSelectorAll("li", "(es) => es.map((e) => e.textContent).join('')")), any("abc"))
	_, err := page.EvalOnSelector("p", "(e) => e.textContent")
	if err == nil || !strings.Contains(err.Error(), `page.$eval: Failed to find element matching selector "p"`) {
		t.Fatal(err)
	}
}

func TestChromiumOnlyAPIsFailAsOnPlaywrightWebKit(t *testing.T) {
	_, page := start(t)
	_, err := page.PDF()
	if err == nil || !strings.Contains(strings.ToLower(err.Error()), "only supported") {
		t.Fatal(err)
	}
}

func TestLaunchPersistentContextKeepsCookiesAndStorageInItsDirectory(t *testing.T) {
	t.Parallel()
	dir := filepath.Join(t.TempDir(), fmt.Sprintf("lab-profile-%d", os.Getpid()))
	url := origin + "/page/storage.html"
	a := must[*ts.PersistentContext](t)(ts.LaunchPersistentContext(dir, ts.LaunchOptions{}))
	p1 := must[*ts.Page](t)(a.NewPage())
	nav(t, p1, url)
	must[any](t)(p1.Evaluate("localStorage.setItem('kept', 'yes')"))
	kept := ts.CookieFor("kept", "yes", url)
	kept.Expires = time.Now().Add(time.Hour).Unix()
	ok(t, a.AddCookies(kept, ts.CookieFor("session", "gone", url)))
	ok(t, a.Close())
	b := must[*ts.PersistentContext](t)(ts.LaunchPersistentContext(dir, ts.LaunchOptions{}))
	defer b.Close()
	p2 := must[*ts.Page](t)(b.NewPage())
	nav(t, p2, url)
	if kept := eval[*string](t, p2, "localStorage.getItem('kept')"); kept == nil || *kept != "yes" {
		t.Fatalf("localStorage kept = %v", kept)
	}
	cookies := eval[string](t, p2, "document.cookie")
	if !strings.Contains(cookies, "kept=yes") || strings.Contains(cookies, "session=") {
		t.Fatal(cookies)
	}
}
