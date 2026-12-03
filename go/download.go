package testsurfer

// Downloads: files a page saved. A headless web view has nowhere to put
// them, so the daemon captures each one and reports it on the stream;
// Path fetches the bytes to disk on first use.

import (
	"fmt"
	"io"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
)

// Download is a file the page saved (Playwright's Download).
type Download struct {
	page     *Page
	id       uint64
	filename string
	size     uint64
	mime     string
	url      string
	failure  *string

	once  sync.Once
	saved string
	err   error
}

func (d *Download) String() string { return fmt.Sprintf("Download(%q)", d.filename) }
func (d *Download) Page() *Page    { return d.page }
func (d *Download) URL() string    { return d.url }

// SuggestedFilename is the name the page gave it (download attribute or Content-Disposition).
func (d *Download) SuggestedFilename() string { return d.filename }
func (d *Download) Mime() string              { return d.mime }
func (d *Download) Size() uint64              { return d.size }

// Failure is why the capture failed, or "".
func (d *Download) Failure() string {
	if d.failure == nil {
		return ""
	}
	return *d.failure
}

// Path is where the file is on disk, fetching it on first call.
func (d *Download) Path() (string, error) {
	d.once.Do(func() {
		if d.failure != nil {
			d.err = newError(KindUsage, "download.path: %s", *d.failure)
			return
		}
		dir := filepath.Join(os.TempDir(), fmt.Sprintf("testsurfer-dl-%d-%d", os.Getpid(), d.id))
		if err := os.MkdirAll(dir, 0o755); err != nil {
			d.err = newError(KindUsage, "download.path: %v", err)
			return
		}
		name := d.filename
		if name == "" {
			name = fmt.Sprintf("download-%d", d.id)
		}
		d.saved, d.err = d.fetch(filepath.Join(dir, name))
	})
	return d.saved, d.err
}

func (d *Download) fetch(dest string) (string, error) {
	p := d.page
	pageID, err := p.ensureOpen()
	if err != nil {
		return "", err
	}
	req := newRequest("vs_download", pageID).flagValue("session", p.sessionID).
		flagValue("id", strconv.FormatUint(d.id, 10)).flagValue("dest", dest)
	resp, err := p.wire.call(req)
	if err != nil {
		return "", err
	}
	for _, l := range resp.body {
		if path, ok := strings.CutPrefix(l, "path\t"); ok {
			return path, nil
		}
	}
	return dest, nil
}

// SaveAs copies the file to path.
func (d *Download) SaveAs(path string) error {
	from, err := d.Path()
	if err != nil {
		return err
	}
	if err := copyFile(from, path); err != nil {
		return newError(KindUsage, "download.saveAs: %v", err)
	}
	return nil
}

// Delete removes the fetched file.
func (d *Download) Delete() error {
	if d.saved != "" {
		_ = os.Remove(d.saved)
	}
	return nil
}

// copyFile copies from to to, creating to's directory.
func copyFile(from, to string) error {
	if err := os.MkdirAll(filepath.Dir(to), 0o755); err != nil {
		return err
	}
	in, err := os.Open(from)
	if err != nil {
		return err
	}
	defer in.Close()
	out, err := os.Create(to)
	if err != nil {
		return err
	}
	if _, err := io.Copy(out, in); err != nil {
		out.Close()
		return err
	}
	return out.Close()
}
