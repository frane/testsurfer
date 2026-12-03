// Package lab is the lab (lab/tests/*.spec.ts), ported case by case:
// one small page in lab/fixtures and one hard case each, run here on
// testsurfer for Go. The same pages run under Playwright and under
// testsurfer for Node and Rust.
//
// Run with a vibesurfer that has the locate capability:
// TESTSURFER_VS=/path/to/vs go test ./lab
package lab

import (
	"os"
	"path/filepath"
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func TestMain(m *testing.M) {
	stop := startServer()
	code := m.Run()
	stop()
	os.Exit(code)
}

// lab is one test's browser, context and page, as Playwright's test
// runner gives each test.
type lab struct {
	browser *ts.Browser
	context *ts.BrowserContext
	page    *ts.Page
}

// newLab launches a browser with the fixture server as base URL, opens
// an isolated context (with options, as Playwright's test.use) and a
// page in it, and closes them when the test ends.
func newLab(t *testing.T, options ...ts.ContextOptions) *lab {
	t.Helper()
	b, err := ts.Launch(ts.LaunchOptions{BaseURL: origin})
	if err != nil {
		t.Fatalf("launch: is the vibesurfer daemon reachable (TESTSURFER_VS)? %v", err)
	}
	ctx, err := b.NewContext(options...)
	if err != nil {
		_ = b.Close()
		t.Fatalf("new context: %v", err)
	}
	p, err := ctx.NewPage()
	if err != nil {
		t.Fatalf("new page: %v", err)
	}
	t.Cleanup(func() {
		_ = ctx.Close()
		_ = b.Close()
	})
	return &lab{browser: b, context: ctx, page: p}
}

// start marks a lab case parallel, as cargo runs the Rust lab's cases,
// and gives it its lab.
func start(t *testing.T, options ...ts.ContextOptions) (*lab, *ts.Page) {
	t.Helper()
	t.Parallel()
	l := newLab(t, options...)
	return l, l.page
}

// ok fails the test on err.
func ok(t *testing.T, err error) {
	t.Helper()
	if err != nil {
		t.Fatal(err)
	}
}

// must returns v, failing the test on err.
func must[T any](t *testing.T) func(v T, err error) T {
	return func(v T, err error) T {
		t.Helper()
		if err != nil {
			t.Fatal(err)
		}
		return v
	}
}

// nav loads url in p, failing the test when the navigation fails.
func nav(t *testing.T, p *ts.Page, url string) *ts.Response {
	t.Helper()
	r, err := p.Goto(url)
	if err != nil {
		t.Fatal(err)
	}
	return r
}

// eval evaluates expr in p as T.
func eval[T any](t *testing.T, p *ts.Page, expr string, arg ...any) T {
	t.Helper()
	v, err := ts.As[T](p.Evaluate(expr, arg...))
	if err != nil {
		t.Fatalf("evaluate %s: %v", expr, err)
	}
	return v
}

// tempFile writes a file in a fresh temporary directory.
func tempFile(t *testing.T, name string, contents []byte) string {
	t.Helper()
	path := filepath.Join(t.TempDir(), name)
	ok(t, os.WriteFile(path, contents, 0o644))
	return path
}

func role(name string) ts.ByRole { return ts.ByRole{Name: name} }
