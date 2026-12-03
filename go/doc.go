// Package testsurfer runs end-to-end tests for the web in Go, with
// Playwright's locators, actions and web-first assertions, on the web
// view the OS already ships: WKWebView on macOS, WebKitGTK on Linux,
// WebView2 on Windows. No browser download.
//
// testsurfer drives a local vibesurfer daemon
// (https://github.com/frane/vibesurfer), fetched and started on first
// use. Locators resolve and wait in the daemon, so a test here behaves
// as the same test in testsurfer for Node or Rust, and all of them
// behave as Playwright's.
//
//	func TestSignIn(t *testing.T) {
//		browser, err := testsurfer.Launch()
//		if err != nil {
//			t.Fatal(err)
//		}
//		defer browser.Close()
//		page, _ := browser.NewPage()
//		if _, err := page.Goto("https://example.com/login"); err != nil {
//			t.Fatal(err)
//		}
//		if err := page.GetByLabel("Email").Fill("ada@example.com"); err != nil {
//			t.Fatal(err)
//		}
//		if err := page.GetByRole("button", testsurfer.ByRole{Name: "Sign in"}).Click(); err != nil {
//			t.Fatal(err)
//		}
//		heading := page.GetByRole("heading", testsurfer.ByRole{Name: "Dashboard"})
//		if err := testsurfer.Expect(heading).ToBeVisible(); err != nil {
//			t.Fatal(err)
//		}
//	}
//
// Every call blocks until it is done and returns an *Error, whose Kind
// says what went wrong. Calls that wait take their timeout from
// LaunchOptions.Timeouts unless an options struct gives one. Waits for
// events (WaitForPopup, WaitForResponse, ...) return a Waiter: create
// it before the action that causes the event, then call Wait.
//
// Arguments that take a text take a string, a TextMatch from Re or
// ReFlags (a JavaScript regular expression, tested in the page), or a
// *regexp.Regexp. Evaluate returns plain JSON values (map[string]any,
// []any, float64, string, bool, nil); As converts one to a Go type.
package testsurfer
