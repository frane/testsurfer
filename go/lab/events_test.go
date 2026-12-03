package lab

// lab/tests/events.spec.ts

import (
	"os"
	"slices"
	"strings"
	"sync"
	"testing"
	"time"

	ts "github.com/frane/testsurfer/go"
)

func TestDownloadFromALinkAndFromABlob(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/download.html")
	isDownload := func(e ts.Event) bool { return e.Name == "download" }
	w1 := page.WaitForEvent(isDownload)
	ok(t, page.GetByText("Download the report").Click())
	d1 := must[ts.Event](t)(w1.Wait()).Download
	equal(t, d1.SuggestedFilename(), "report.txt")
	equal(t, string(must[[]byte](t)(os.ReadFile(must[string](t)(d1.Path())))), "lab report")
	w2 := page.WaitForEvent(isDownload)
	ok(t, page.GetByRole("button", role("Save a blob")).Click())
	d2 := must[ts.Event](t)(w2.Wait()).Download
	equal(t, d2.SuggestedFilename(), "made.txt")
	equal(t, string(must[[]byte](t)(os.ReadFile(must[string](t)(d2.Path())))), "made here")
}

func TestLoadDomcontentloadedAndFramenavigated(t *testing.T) {
	_, page := start(t)
	var mu sync.Mutex
	var seen []string
	page.On(func(e ts.Event) {
		var s string
		switch e.Name {
		case "domcontentloaded":
			s = "dom"
		case "load":
			s = "load"
		case "framenavigated":
			path := ""
			if _, rest, found := strings.Cut(e.URL, "://"); found {
				if i := strings.Index(rest, "/"); i >= 0 {
					path = rest[i:]
				}
			}
			s = "nav " + path
		default:
			return
		}
		mu.Lock()
		seen = append(seen, s)
		mu.Unlock()
	})
	nav(t, page, "/page/nav-a.html")
	both := func() (bool, error) {
		mu.Lock()
		defer mu.Unlock()
		return slices.Contains(seen, "load") && slices.Contains(seen, "dom"), nil
	}
	ok(t, ts.ExpectPoll(both).WithTimeout(5*time.Second).ToEqual(true))
	mu.Lock()
	defer mu.Unlock()
	if !slices.Contains(seen, "nav /page/nav-a.html") {
		t.Fatal(seen)
	}
}
