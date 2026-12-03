# testsurfer for Go

**Playwright-style end-to-end tests in Go, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input.

```sh
go get github.com/frane/testsurfer/go
```

```go
import (
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func TestSignIn(t *testing.T) {
	browser, err := ts.Launch()
	if err != nil {
		t.Fatal(err)
	}
	defer browser.Close()
	page, _ := browser.NewPage()
	page.Goto("https://example.com/login")
	page.GetByLabel("Email").Fill("ada@example.com")
	page.GetByRole("button", ts.ByRole{Name: "Sign in"}).Click()
	if err := ts.Expect(page.GetByRole("heading", ts.ByRole{Name: "Dashboard"})).ToBeVisible(); err != nil {
		t.Fatal(err)
	}
}
```

Locators wait and assertions retry, as in Playwright. A test behaves the same here as in testsurfer for Node and Rust.

[How it works and what it covers](https://github.com/frane/testsurfer/blob/main/docs/go.md) · [API on pkg.go.dev](https://pkg.go.dev/github.com/frane/testsurfer/go) · Apache-2.0
