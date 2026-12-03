package lab

// lab/tests/tracing.spec.ts, and toHaveScreenshot / toMatchSnapshot as
// test/screenshot.test.ts checks them for Node.

import (
	"archive/zip"
	"encoding/json"
	"io"
	"os"
	"path/filepath"
	"slices"
	"strings"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func TestTracingWritesATraceWithActionsScreenshotsAndNetwork(t *testing.T) {
	l, page := start(t)
	file := os.Getenv("KEEP_TRACE")
	if file == "" {
		file = filepath.Join(t.TempDir(), "trace.zip")
	}
	ok(t, l.context.Tracing().Start(ts.TraceOptions{Screenshots: true}))
	nav(t, page, "/network/fetcher.html")
	ok(t, page.GetByRole("button", role("Load")).Click())
	ok(t, expect(page.GetByRole("listitem")).ToHaveCount(3))
	ok(t, l.context.Tracing().Stop(file))

	z := must[*zip.ReadCloser](t)(zip.OpenReader(file))
	defer z.Close()
	get := func(suffix string) string {
		for _, f := range z.File {
			if strings.HasSuffix(f.Name, suffix) {
				r := must[io.ReadCloser](t)(f.Open())
				defer r.Close()
				return string(must[[]byte](t)(io.ReadAll(r)))
			}
		}
		return ""
	}
	var events []map[string]any
	for _, line := range strings.Split(strings.TrimSpace(get(".trace")), "\n") {
		var e map[string]any
		ok(t, json.Unmarshal([]byte(line), &e))
		events = append(events, e)
	}
	equal(t, events[0]["type"], any("context-options"))
	if !slices.ContainsFunc(events, func(e map[string]any) bool { return e["type"] == "before" && e["method"] == "click" }) {
		t.Fatal("no click in the trace")
	}
	if !slices.ContainsFunc(events, func(e map[string]any) bool { return e["type"] == "screencast-frame" }) {
		t.Fatal("no screencast frame in the trace")
	}
	if !strings.Contains(get(".network"), "/api/items") {
		t.Fatal("no /api/items in the network log")
	}
}

// TestScreenshotsMatchTheirBaselines is not parallel: it sets the
// process-wide snapshot directories, which Go allows only outside
// parallel tests.
func TestScreenshotsMatchTheirBaselines(t *testing.T) {
	dir := t.TempDir()
	t.Setenv("TESTSURFER_SNAPSHOT_DIR", filepath.Join(dir, "baselines"))
	t.Setenv("TESTSURFER_OUTPUT_DIR", filepath.Join(dir, "results"))
	t.Setenv("TESTSURFER_UPDATE_SNAPSHOTS", "")

	l := newLab(t)
	page := l.page
	ok(t, page.SetContent("<div id=box style='width:80px;height:40px;background:#08f'></div>"))
	opts := ts.ScreenshotOptions{Timeout: 2 * time.Second}
	box := page.Locator("#box")

	first := expect(box).ToHaveScreenshot("box.png", opts)
	if first == nil || !strings.Contains(first.Error(), "no baseline; wrote") {
		t.Fatalf("no baseline yet, got %v", first)
	}
	ok(t, expect(box).ToHaveScreenshot("box.png", opts))
	if ts.ExpectPage(page).ToHaveScreenshot("whole.png", opts) == nil {
		t.Fatal("the first page shot should write its baseline and fail")
	}
	ok(t, ts.ExpectPage(page).ToHaveScreenshot("whole.png", opts))

	must[any](t)(page.Evaluate("document.getElementById('box').style.background = '#f80'"))
	changed := expect(box).ToHaveScreenshot("box.png", opts)
	if changed == nil || !strings.Contains(changed.Error(), "pixels differ") {
		t.Fatalf("the box changed colour, got %v", changed)
	}
	for _, f := range []string{"box-actual.png", "box-diff.png"} {
		if _, err := os.Stat(filepath.Join(dir, "results", f)); err != nil {
			t.Fatal(err)
		}
	}

	// Bytes that are not images compare byte for byte.
	if ts.MatchSnapshot([]byte("hello"), "greeting.txt") == nil {
		t.Fatal("written first")
	}
	ok(t, ts.MatchSnapshot([]byte("hello"), "greeting.txt"))
	if ts.MatchSnapshot([]byte("bye"), "greeting.txt") == nil {
		t.Fatal("differs")
	}
}
