package lab

// lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts

import (
	"bytes"
	"encoding/json"
	"os"
	"path/filepath"
	"strings"
	"sync/atomic"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func isWebm(t *testing.T, path string) bool {
	t.Helper()
	b, err := os.ReadFile(path)
	return err == nil && len(b) > 1000 && bytes.Equal(b[:4], []byte{0x1a, 0x45, 0xdf, 0xa3})
}

func TestRecordHarWritesTheExchangesRouteFromHarAnswersFromThem(t *testing.T) {
	l, _ := start(t)
	file := filepath.Join(t.TempDir(), "items.har")
	rec := must[*ts.BrowserContext](t)(l.browser.NewContext(ts.ContextOptions{RecordHar: &ts.RecordHar{Path: file, URLFilter: "**/api/**"}}))
	p1 := must[*ts.Page](t)(rec.NewPage())
	nav(t, p1, origin+"/network/fetcher.html")
	ok(t, p1.GetByRole("button", role("Load")).Click())
	ok(t, expect(p1.GetByRole("listitem")).ToHaveCount(3))
	ok(t, rec.Close())

	var har map[string]any
	ok(t, json.Unmarshal(must[[]byte](t)(os.ReadFile(file)), &har))
	entries := har["log"].(map[string]any)["entries"].([]any)
	var entry map[string]any
	for _, e := range entries {
		m := e.(map[string]any)
		if u, _ := m["request"].(map[string]any)["url"].(string); strings.HasSuffix(u, "/api/items") {
			entry = m
		}
	}
	if entry == nil {
		t.Fatal("no items entry")
	}
	content := entry["response"].(map[string]any)["content"].(map[string]any)
	if text, _ := content["text"].(string); !strings.Contains(text, "alpha") {
		t.Fatal(content)
	}
	content["text"] = `{"items":["from","the","har","file"]}`
	ok(t, os.WriteFile(file, must[[]byte](t)(json.Marshal(har)), 0o644))

	ctx := must[*ts.BrowserContext](t)(l.browser.NewContext())
	p2 := must[*ts.Page](t)(ctx.NewPage())
	ok(t, p2.RouteFromHAR(file, ts.RouteFromHAROptions{URL: "**/api/**", NotFound: ts.HarAbort}))
	nav(t, p2, origin+"/network/fetcher.html")
	ok(t, p2.GetByRole("button", role("Load")).Click())
	ok(t, expect(p2.GetByRole("listitem")).ToHaveCount(4))
	ok(t, ctx.Close())
}

func TestRecordVideoWritesAVideoWhenThePageCloses(t *testing.T) {
	l, _ := start(t)
	dir := t.TempDir()
	ctx := must[*ts.BrowserContext](t)(l.browser.NewContext(ts.ContextOptions{RecordVideo: &ts.RecordVideo{Dir: dir}}))
	page := must[*ts.Page](t)(ctx.NewPage())
	nav(t, page, origin+"/page/nav-a.html")
	page.WaitForTimeout(500 * time.Millisecond)
	ok(t, page.Close())
	video := page.Video()
	if video == nil {
		t.Fatal("no video")
	}
	file := must[string](t)(video.Path())
	if !isWebm(t, file) {
		t.Fatal(file)
	}
	equal(t, filepath.Dir(file), dir)
	equal(t, filepath.Ext(file), ".webm")
	ok(t, ctx.Close())
}

func TestScreencastFramesAVideoAndAnnotations(t *testing.T) {
	_, page := start(t)
	file := filepath.Join(t.TempDir(), "cast.webm")
	var frames atomic.Int64
	nav(t, page, "/actions/click.html")
	cast := must[*ts.Disposable](t)(page.Screencast().Start(ts.ScreencastOptions{
		Path:    file,
		OnFrame: func(ts.ScreencastFrame) { frames.Add(1) },
	}))
	ok(t, page.Screencast().ShowChapter("Clicking", "one button", 300*time.Millisecond))
	overlay := must[*ts.Disposable](t)(page.Screencast().ShowOverlay(`<b id="note">note</b>`))
	page.WaitForTimeout(600 * time.Millisecond)
	ok(t, overlay.Dispose())
	ok(t, cast.Dispose())
	if frames.Load() == 0 {
		t.Fatal("no frames")
	}
	if !isWebm(t, file) {
		t.Fatal(file)
	}
}
