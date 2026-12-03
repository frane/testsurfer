package testsurfer

// Videos and screencasts: vs_record writes WebM in the daemon;
// screencast frames are screenshots; chapters and overlays are page
// elements in a top layer.

import (
	"fmt"
	"os"
	"path/filepath"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

const recordFPS = "25"

// RecordVideo records every page of the context to a WebM in Dir.
type RecordVideo struct {
	Dir string
	// Width is the frame width in px (default: the page's).
	Width int
}

// Video is a page's recorded video; its file is there once the page closes.
type Video struct {
	done chan struct{}
	once sync.Once
	path string
	err  error
}

// Path is the video's path, once the page has closed and the file is written.
func (v *Video) Path() (string, error) {
	<-v.done
	return v.path, v.err
}

// SaveAs copies the video to path.
func (v *Video) SaveAs(path string) error {
	from, err := v.Path()
	if err != nil {
		return err
	}
	if err := copyFile(from, path); err != nil {
		return newError(KindUsage, "video.saveAs: %v", err)
	}
	return nil
}

func (v *Video) finish(path string, err error) {
	v.once.Do(func() {
		v.path, v.err = path, err
		close(v.done)
	})
}

// recorder is a page's recording state.
type recorder struct {
	mu    sync.Mutex
	dir   string
	video *Video
}

var videoSeq atomic.Uint64

func (p *Page) recordStartOn(pageID string, width int) error {
	req := newRequest("vs_record", "start", pageID).flagValue("session", p.sessionID).
		flagValue("fps", recordFPS).flagValue("format", "webm")
	if width > 0 {
		req.flagValue("width", strconv.Itoa(width))
	}
	_, err := p.wire.call(req)
	return err
}

// beginVideo starts recording a page that just opened into the context's RecordVideo dir.
func (p *Page) beginVideo(pageID string, rv *RecordVideo) error {
	p.recorder.mu.Lock()
	if p.recorder.video != nil {
		p.recorder.mu.Unlock()
		return nil
	}
	p.recorder.dir = rv.Dir
	p.recorder.video = &Video{done: make(chan struct{})}
	p.recorder.mu.Unlock()
	return p.recordStartOn(pageID, rv.Width)
}

func (p *Page) recordStart(width int) error {
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	return p.recordStartOn(id, width)
}

// recordStop stops recording; it returns the file the daemon wrote, or "".
func (p *Page) recordStop(pageID string) string {
	r, err := p.wire.call(newRequest("vs_record", "stop", pageID).flagValue("session", p.sessionID))
	if err != nil {
		return ""
	}
	for _, l := range r.body {
		if path, ok := strings.CutPrefix(l, "path\t"); ok {
			return path
		}
	}
	return ""
}

// finishVideo finishes the video before the page's web view goes.
func (p *Page) finishVideo(pageID string) {
	p.recorder.mu.Lock()
	v, dir := p.recorder.video, p.recorder.dir
	p.recorder.mu.Unlock()
	if v == nil {
		return
	}
	recorded := p.recordStop(pageID)
	if recorded == "" {
		v.finish("", newError(KindUsage, "video: the recording ended without a file"))
		return
	}
	_ = os.MkdirAll(dir, 0o755)
	ext := strings.TrimPrefix(filepath.Ext(recorded), ".")
	if ext == "" {
		ext = "webm"
	}
	to := filepath.Join(dir, fmt.Sprintf("%d-%d.%s", os.Getpid(), videoSeq.Add(1), ext))
	if err := os.Rename(recorded, to); err != nil {
		if err := copyFile(recorded, to); err != nil {
			v.finish("", newError(KindUsage, "video: %v", err))
			return
		}
	}
	v.finish(to, nil)
}

// Video is the page's video, when its context records them; nil otherwise.
func (p *Page) Video() *Video {
	p.recorder.mu.Lock()
	defer p.recorder.mu.Unlock()
	return p.recorder.video
}

// ScreencastFrame is one screencast frame: a PNG of the viewport.
type ScreencastFrame struct {
	Data []byte
	// Timestamp is Unix milliseconds.
	Timestamp int64
}

// ScreencastOptions say what a screencast does: frames to OnFrame
// (about every 100 ms) and a video to Path.
type ScreencastOptions struct {
	OnFrame func(ScreencastFrame)
	Path    string
	Width   int
}

type castState struct {
	running atomic.Bool
	mu      sync.Mutex
	path    string
	seq     atomic.Uint64
}

// Screencast is a page's screencast (Playwright's page.screencast).
type Screencast struct {
	page  *Page
	state *castState
}

// Disposable ends what started it when disposed.
type Disposable struct{ end func() error }

// Dispose ends it.
func (d *Disposable) Dispose() error { return d.end() }

const overlayLayer = `(() => {
  let l = document.getElementById('__ts_overlays');
  if (!l) {
    l = document.createElement('div');
    l.id = '__ts_overlays';
    l.style.cssText = 'position:fixed;inset:0;pointer-events:none;z-index:2147483647;';
    (document.body || document.documentElement).appendChild(l);
  }
  return l;
})()`

func escapeHTML(s string) string {
	return strings.NewReplacer("&", "&amp;", "<", "&lt;", ">", "&gt;", `"`, "&quot;").Replace(s)
}

// Start starts sending frames and/or recording a video.
func (s *Screencast) Start(options ScreencastOptions) (*Disposable, error) {
	s.state.running.Store(true)
	if options.Path != "" {
		s.state.mu.Lock()
		s.state.path = options.Path
		s.state.mu.Unlock()
		if err := s.page.recordStart(options.Width); err != nil {
			return nil, err
		}
	}
	if onFrame := options.OnFrame; onFrame != nil {
		// The first frame before Start returns: on a busy machine a short
		// screencast could otherwise end before the loop's first capture.
		if data, err := s.page.Screenshot(); err == nil {
			onFrame(ScreencastFrame{Data: data, Timestamp: time.Now().UnixMilli()})
		}
		go func() {
			for s.state.running.Load() {
				if data, err := s.page.Screenshot(); err == nil {
					onFrame(ScreencastFrame{Data: data, Timestamp: time.Now().UnixMilli()})
				}
				time.Sleep(100 * time.Millisecond)
			}
		}()
	}
	return &Disposable{end: s.Stop}, nil
}

// Stop stops frames and the recording, copying the video to its path.
func (s *Screencast) Stop() error {
	s.state.running.Store(false)
	s.state.mu.Lock()
	to := s.state.path
	s.state.path = ""
	s.state.mu.Unlock()
	if to == "" {
		return nil
	}
	id, err := s.page.ensureOpen()
	if err != nil {
		return err
	}
	if recorded := s.page.recordStop(id); recorded != "" {
		if err := copyFile(recorded, to); err != nil {
			return newError(KindUsage, "screencast: %v", err)
		}
	}
	return nil
}

func (s *Screencast) overlay(html string, d time.Duration, place string) (string, error) {
	id := fmt.Sprintf("__ts_overlay_%d", s.state.seq.Add(1))
	script := `([id, html, duration, where]) => {
              const l = ` + overlayLayer + `;
              const d = document.createElement('div');
              d.id = id;
              d.style.cssText = 'position:absolute;' + where;
              d.innerHTML = html;
              l.appendChild(d);
              if (duration > 0) setTimeout(() => d.remove(), duration);
              return null;
            }`
	_, err := s.page.Evaluate(script, []any{id, html, d.Milliseconds(), place})
	return id, err
}

// ShowChapter shows a full-page title card for d (2 s when zero).
func (s *Screencast) ShowChapter(title, description string, d time.Duration) error {
	desc := ""
	if description != "" {
		desc = `<div style="font:400 18px system-ui;margin-top:8px">` + escapeHTML(description) + `</div>`
	}
	html := `<div style="position:absolute;inset:0;display:flex;flex-direction:column;align-items:center;justify-content:center;background:rgba(0,0,0,.6);color:#fff;font:600 32px system-ui">` +
		escapeHTML(title) + desc + `</div>`
	if d == 0 {
		d = 2 * time.Second
	}
	if _, err := s.overlay(html, d, "inset:0;"); err != nil {
		return err
	}
	time.Sleep(d)
	return nil
}

// ShowOverlay shows html over the page until disposed.
func (s *Screencast) ShowOverlay(html string) (*Disposable, error) {
	id, err := s.overlay(html, 0, "top:0;left:0;")
	if err != nil {
		return nil, err
	}
	return &Disposable{end: func() error {
		_, err := s.page.Evaluate("(id) => { const n = document.getElementById(id); if (n) n.remove(); return null; }", id)
		return err
	}}, nil
}

// Screencast gives screencast frames, video and annotations for this page.
func (p *Page) Screencast() *Screencast { return &Screencast{page: p, state: &castState{}} }
