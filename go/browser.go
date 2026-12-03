package testsurfer

// Browser: a vibesurfer session and the options its pages get.

import (
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// Timeouts are the default waits, as Playwright's test runner sets them.
// A zero field takes its default.
type Timeouts struct {
	// Action is how long actions (click, fill, ...) wait for their element. Default 10 s.
	Action time.Duration
	// Expect is how long web-first assertions poll. Default 5 s.
	Expect time.Duration
	// Navigation is how long navigations wait. Default 30 s.
	Navigation time.Duration
}

func (t Timeouts) withDefaults() Timeouts {
	if t.Action == 0 {
		t.Action = 10 * time.Second
	}
	if t.Expect == 0 {
		t.Expect = 5 * time.Second
	}
	if t.Navigation == 0 {
		t.Navigation = 30 * time.Second
	}
	return t
}

// InputMode is the cursor and keyboard cadence for trusted input.
type InputMode int

const (
	// Robotic input is instant: right for tests.
	Robotic InputMode = iota
	// Careful input makes a single move, no path.
	Careful
	// Human input takes a humanized path and timing, for flows that score input behavior.
	Human
)

func (m InputMode) String() string {
	switch m {
	case Careful:
		return "careful"
	case Human:
		return "human"
	}
	return "robotic"
}

// Size is a width and height in CSS pixels.
type Size struct {
	Width  int
	Height int
}

// LaunchOptions are the options every page of the browser starts with.
type LaunchOptions struct {
	Timeouts Timeouts
	// InputMode is the cursor and keyboard cadence. Robotic (instant)
	// suits tests; Human makes a humanized path for flows behind bot detection.
	InputMode InputMode
	// BaseURL is what relative Goto URLs resolve against, e.g. http://localhost:3000.
	BaseURL string
	// TestIDAttribute is the attribute GetByTestId matches. Default data-testid.
	TestIDAttribute string
	// Viewport is the page size in CSS pixels. Default 1280x720.
	Viewport *Size
	// NoViewport keeps the engine's own page size.
	NoViewport bool
	// DeviceScaleFactor is the device pixel ratio for screenshots. Default 1.
	DeviceScaleFactor float64
}

func (o LaunchOptions) withDefaults() LaunchOptions {
	o.Timeouts = o.Timeouts.withDefaults()
	if o.Viewport == nil && !o.NoViewport {
		o.Viewport = &Size{1280, 720}
	}
	if o.NoViewport {
		o.Viewport = nil
	}
	if o.DeviceScaleFactor == 0 {
		o.DeviceScaleFactor = 1
	}
	if o.TestIDAttribute == "" {
		o.TestIDAttribute = "data-testid"
	}
	return o
}

// Browser is a connection to the vibesurfer daemon with a session of its own.
type Browser struct {
	wire      *wire
	sessionID string
	options   LaunchOptions
	version   string

	mu         sync.Mutex
	contexts   []*BrowserContext
	defaultCtx *BrowserContext
	closed     atomic.Bool
}

func firstOr[T any](opts []T) T {
	var zero T
	if len(opts) > 0 {
		return opts[0]
	}
	return zero
}

// Launch connects to the daemon (fetching and starting it if needed)
// and opens a session.
func Launch(options ...LaunchOptions) (*Browser, error) {
	address, err := daemonAddress()
	if err != nil {
		return nil, err
	}
	return Connect(address, options...)
}

// Connect connects to a daemon at address (its socket path, or pipe on Windows).
func Connect(address string, options ...LaunchOptions) (*Browser, error) {
	w := newWire(address)
	status, err := w.call(newRequest("vs_status"))
	if err != nil {
		return nil, err
	}
	version, flags := daemonLine(status.body)
	if !contains(flags, "locate") {
		return nil, newError(KindConnection, "vibesurfer %s is too old for testsurfer: it needs %s or newer (the `locate` capability)", version, PinnedVibesurfer)
	}
	open, err := w.call(newRequest("vs_session_open"))
	if err != nil {
		return nil, err
	}
	if len(open.body) == 0 {
		return nil, newError(KindConnection, "vs_session_open returned no session id")
	}
	return &Browser{wire: w, sessionID: open.body[0], options: firstOr(options).withDefaults(), version: version}, nil
}

// Version is the vibesurfer daemon's version.
func (b *Browser) Version() string { return b.version }

// NewContext opens a context: its own session, with its own cookie and
// storage jar, discarded on close, as a Playwright context is.
func (b *Browser) NewContext(options ...ContextOptions) (*BrowserContext, error) {
	ctx, err := openContext(b, firstOr(options))
	if err != nil {
		return nil, err
	}
	b.mu.Lock()
	b.contexts = append(b.contexts, ctx)
	b.mu.Unlock()
	return ctx, nil
}

// DefaultContext is the browser's own session as a context.
func (b *Browser) DefaultContext() *BrowserContext {
	b.mu.Lock()
	defer b.mu.Unlock()
	if b.defaultCtx == nil {
		b.defaultCtx = makeContext(b, b.sessionID, false, false, nil)
	}
	return b.defaultCtx
}

// NewPage opens a page in a new context of its own, as Playwright's
// browser.newPage. Goto loads a URL.
func (b *Browser) NewPage() (*Page, error) {
	ctx, err := b.NewContext()
	if err != nil {
		return nil, err
	}
	return ctx.NewPage()
}

// IsConnected reports whether the browser is open (Close not called yet).
func (b *Browser) IsConnected() bool { return !b.closed.Load() }

// Contexts are the contexts this browser opened, the default one first.
func (b *Browser) Contexts() []*BrowserContext {
	b.mu.Lock()
	defer b.mu.Unlock()
	var out []*BrowserContext
	if b.defaultCtx != nil {
		out = append(out, b.defaultCtx)
	}
	return append(out, b.contexts...)
}

// Close closes every context and the session.
func (b *Browser) Close() error {
	b.closed.Store(true)
	b.mu.Lock()
	contexts := b.contexts
	b.contexts = nil
	def := b.defaultCtx
	b.defaultCtx = nil
	b.mu.Unlock()
	for _, c := range contexts {
		_ = c.Close()
	}
	if def != nil {
		_ = def.Close()
	}
	_, _ = b.wire.call(newRequest("vs_session_close", b.sessionID))
	b.wire.close()
	return nil
}

func (b *Browser) forget(ctx *BrowserContext) {
	b.mu.Lock()
	defer b.mu.Unlock()
	for i, c := range b.contexts {
		if c == ctx {
			b.contexts = append(b.contexts[:i], b.contexts[i+1:]...)
			return
		}
	}
}

// daemonLine reads the version and capability flags from vs_status's daemon line.
func daemonLine(body []string) (string, []string) {
	version := ""
	var flags []string
	for _, line := range body {
		if !strings.HasPrefix(line, "daemon") {
			continue
		}
		fields := strings.Split(line, "\t")
		for _, f := range fields[1:] {
			k, v, ok := strings.Cut(f, "=")
			if !ok {
				continue
			}
			switch k {
			case "version":
				version = v
			case "flags":
				flags = nil
				for _, x := range strings.Split(v, ",") {
					flags = append(flags, strings.TrimSpace(x))
				}
			}
		}
		break
	}
	return version, flags
}
