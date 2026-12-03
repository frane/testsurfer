package testsurfer

// Locator calls built on the others: Normalize, Drop and Screenshot.

import (
	"encoding/base64"
	"fmt"
	"os"
	"path/filepath"
	"strings"
	"time"
)

func unique(l *Locator) bool {
	n, err := l.Count()
	return err == nil && n == 1
}

// Normalize is the most readable locator that finds the same single
// element: by test id, then by role and name, then by text; this one otherwise.
func (l *Locator) Normalize() (*Locator, error) {
	p := l.page
	if id, ok, err := l.GetAttribute(p.testIDAttribute()); err == nil && ok {
		if c := p.GetByTestId(id); unique(c) {
			return c, nil
		}
	}
	role, rerr := readAs[string](l, "locator.normalize", "role", map[string]any{})
	name, nerr := readAs[string](l, "locator.normalize", "name", map[string]any{})
	if rerr == nil && nerr == nil && role != "" && name != "" && role != "text" {
		if c := p.GetByRole(role, ByRole{Name: name, Exact: Bool(true)}); unique(c) {
			return c, nil
		}
	}
	text, _ := l.TextContent()
	if text = strings.TrimSpace(text); text != "" {
		if c := p.GetByText(text, TextOptions{Exact: true}); unique(c) {
			return c, nil
		}
	}
	return l, nil
}

// Drop drops files and strings on the element as a native drag from
// another application: data maps a MIME type to a string.
func (l *Locator) Drop(files []InputFile, data map[string]string) error {
	b, err := l.BoundingBox()
	if err != nil {
		return err
	}
	if b == nil {
		return newError(KindTimeout, "locator.drop: %s is not rendered", l)
	}
	x, y := b.X+b.Width/2, b.Y+b.Height/2
	dir := filepath.Join(os.TempDir(), fmt.Sprintf("testsurfer-drop-%d-%d", os.Getpid(), time.Now().UnixNano()))
	defer os.RemoveAll(dir)
	paths := []string{}
	for _, f := range files {
		if f.Path != "" {
			paths = append(paths, f.Path)
			continue
		}
		if err := os.MkdirAll(dir, 0o755); err != nil {
			return newError(KindUsage, "locator.drop: %v", err)
		}
		p := filepath.Join(dir, f.Name)
		if err := os.WriteFile(p, f.Buffer, 0o644); err != nil {
			return newError(KindUsage, "locator.drop: %v", err)
		}
		paths = append(paths, p)
	}
	pairs := [][]string{}
	for _, k := range sortedKeys(data) {
		pairs = append(pairs, []string{k, data[k]})
	}
	payload := map[string]any{"files": paths, "data": pairs}
	pageID, err := l.page.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_drop", pageID, fmtNum(x), fmtNum(y), base64.StdEncoding.EncodeToString([]byte(jsonText(payload)))).
		flagValue("session", l.page.sessionID)
	resp, err := l.page.wire.call(req)
	if err != nil {
		return err
	}
	if len(resp.body) == 0 || resp.body[0] != "accepted" {
		return newError(KindUsage, "locator.drop: the page did not accept the drop")
	}
	return nil
}

// Screenshot is a PNG of the element, scrolled into view first.
func (l *Locator) Screenshot() ([]byte, error) {
	if err := l.ScrollIntoViewIfNeeded(); err != nil {
		return nil, err
	}
	b, err := l.BoundingBox()
	if err != nil {
		return nil, err
	}
	if b == nil {
		return nil, newError(KindTimeout, "locator.screenshot: %s is not rendered", l)
	}
	return l.page.capture(false, b)
}

// PDF fails: PDF generation needs Chromium, as in Playwright on WebKit.
func (p *Page) PDF() ([]byte, error) {
	return nil, newError(KindUsage, "page.pdf: PDF generation is only supported for Headless Chromium")
}
