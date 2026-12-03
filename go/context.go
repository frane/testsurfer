package testsurfer

// BrowserContext: a session with its own cookie and storage jar.

import (
	"sync"
	"sync/atomic"
	"time"
)

// ContextOptions say how to open a context. Each mirrors a Playwright
// browser.newContext option of the same name.
type ContextOptions struct {
	// Isolated gives the context its own in-memory cookie and storage jar,
	// discarded on close. Nil means true; false shares the engine's persistent jar.
	Isolated *bool
	// Intercept sends every request through vibesurfer's proxy, which
	// routes, network and page events need. Nil means true (isolated contexts only).
	Intercept *bool
	// IgnoreHTTPSErrors accepts invalid TLS certificates.
	IgnoreHTTPSErrors bool
	// UserAgent sets navigator.userAgent and the User-Agent header.
	UserAgent string
	// Locale sets navigator.language, Intl defaults and Accept-Language, e.g. de-DE.
	Locale string
	// TimezoneID is the local time zone, an IANA name such as Asia/Tokyo.
	TimezoneID string
	// HasTouch turns on touch events and the coarse pointer media features.
	HasTouch bool
	// IsMobile lays pages out as a phone does (implies HasTouch).
	IsMobile bool
	// JavaScriptEnabled false runs no page script. Nil means true.
	JavaScriptEnabled *bool
	// BypassCSP drops the pages' Content-Security-Policy.
	BypassCSP   bool
	Geolocation *Geolocation
	// Permissions are granted permissions, such as geolocation.
	Permissions []string
	Offline     bool
	// ExtraHTTPHeaders are headers every request carries.
	ExtraHTTPHeaders map[string]string
	HTTPCredentials  *HTTPCredentials
	// Media holds the media features every page starts with.
	Media Media
	// StorageState holds cookies and localStorage to start with.
	StorageState *StorageState
	// RecordVideo records every page to a WebM in a directory.
	RecordVideo *RecordVideo
	// RecordHar writes the context's exchanges to a HAR when it closes.
	RecordHar *RecordHar
}

// BrowserContext is a set of pages sharing cookies and storage.
type BrowserContext struct {
	browser   *Browser
	sessionID string
	// own: opened for this context, so closing it closes the session.
	own bool
	// events: an intercepting session with page events, so events and routes work.
	events bool
	hub    *hub
	closed atomic.Bool

	mu          sync.Mutex
	pages       []*Page
	initScripts []string
	granted     []string
	recordVideo *RecordVideo
	// recordingHar: a HAR is recording; Close writes it.
	recordingHar atomic.Bool
}

func openContext(b *Browser, o ContextOptions) (*BrowserContext, error) {
	isolated := o.Isolated == nil || *o.Isolated
	intercept := (o.Intercept == nil || *o.Intercept) && isolated
	req := newRequest("vs_session_open")
	if isolated {
		req.flag("isolated")
	}
	if intercept {
		// Popups open as their own pages, and page events reach the
		// same stream as the network's.
		req.flag("intercept").flag("popups").flag("events")
		if o.IgnoreHTTPSErrors {
			req.flag("ignore-https-errors")
		}
	}
	resp, err := b.wire.call(req)
	if err != nil {
		return nil, err
	}
	if len(resp.body) == 0 {
		return nil, newError(KindConnection, "vs_session_open returned no session id")
	}
	ctx := makeContext(b, resp.body[0], true, intercept, o.RecordVideo)
	ctx.granted = append([]string(nil), o.Permissions...)
	if intercept {
		startEvents(ctx)
	}
	if err := ctx.emulate(initialEmulation(o)); err != nil {
		return nil, err
	}
	if o.StorageState != nil {
		if err := ctx.applyStorageState(o.StorageState); err != nil {
			return nil, err
		}
	}
	if o.RecordHar != nil {
		if err := ctx.startHar(o.RecordHar); err != nil {
			return nil, err
		}
		ctx.recordingHar.Store(true)
	}
	return ctx, nil
}

func makeContext(b *Browser, sessionID string, own, events bool, rv *RecordVideo) *BrowserContext {
	return &BrowserContext{browser: b, sessionID: sessionID, own: own, events: events, hub: newHub(), recordVideo: rv}
}

func (c *BrowserContext) needEvents(what string) error {
	if c.events {
		return nil
	}
	return newError(KindUsage, "%s needs an intercepting context (the default ContextOptions)", what)
}

// remember keeps a page the context did not open itself (a popup).
func (c *BrowserContext) remember(p *Page) {
	c.mu.Lock()
	c.pages = append(c.pages, p)
	c.mu.Unlock()
}

// Browser is the browser this context belongs to.
func (c *BrowserContext) Browser() *Browser { return c.browser }

// NewPage opens a page; Goto loads a URL.
func (c *BrowserContext) NewPage() (*Page, error) {
	p := newPage(c)
	c.mu.Lock()
	c.pages = append(c.pages, p)
	c.mu.Unlock()
	return p, nil
}

// Pages are the pages open in this context, popups included.
func (c *BrowserContext) Pages() []*Page {
	c.mu.Lock()
	defer c.mu.Unlock()
	kept := c.pages[:0]
	for _, p := range c.pages {
		if !p.IsClosed() {
			kept = append(kept, p)
		}
	}
	c.pages = kept
	return append([]*Page(nil), kept...)
}

func (c *BrowserContext) contextInitScripts() []string {
	c.mu.Lock()
	defer c.mu.Unlock()
	return append([]string(nil), c.initScripts...)
}

// AddInitScript adds a script every page of the context runs at the
// start of each document, before the page's own.
func (c *BrowserContext) AddInitScript(source string) error {
	c.mu.Lock()
	c.initScripts = append(c.initScripts, source)
	c.mu.Unlock()
	for _, p := range c.Pages() {
		if err := p.installInitScript(source); err != nil {
			return err
		}
	}
	return nil
}

// ExposeFunction makes name(...args) in every page call f here, as
// Playwright's exposeFunction.
func (c *BrowserContext) ExposeFunction(name string, f func(args []any) (any, error)) error {
	if err := c.needEvents("context.exposeFunction"); err != nil {
		return err
	}
	if err := c.hub.state.addBinding(name, f); err != nil {
		return err
	}
	script := bindingScript(name)
	if err := c.AddInitScript(script); err != nil {
		return err
	}
	for _, p := range c.Pages() {
		_, _ = p.Evaluate("(" + script + ", 0)")
	}
	return nil
}

// Route answers every request of the context's pages whose URL matches
// url (a ** glob, an exact URL, or a pattern) with handler.
func (c *BrowserContext) Route(url any, handler func(*Route) error) error {
	if err := c.needEvents("context.route"); err != nil {
		return err
	}
	m, err := newURLMatcher(url, func(s string) string { return resolveAgainst(c.browser.options.BaseURL, s) })
	if err != nil {
		return err
	}
	c.hub.state.addRoute(m, handler, 0)
	return c.hub.syncRouting(c.browser.wire, c.sessionID)
}

// UnrouteAll removes every route of the context.
func (c *BrowserContext) UnrouteAll() error {
	c.hub.state.clearRoutes()
	return c.hub.syncRouting(c.browser.wire, c.sessionID)
}

// On runs f for every event of the context's pages. It returns an id for RemoveListener.
func (c *BrowserContext) On(f func(Event)) uint64 { return c.hub.state.addListener(f) }

// RemoveListener removes a listener On added.
func (c *BrowserContext) RemoveListener(id uint64) { c.hub.state.removeListener(id) }

// WaitForPage waits for the next page opened in the context. Call it
// before the action that opens the page, then Wait.
func (c *BrowserContext) WaitForPage() *Waiter[*Page] {
	w := c.hub.state.waiter(func(e Event) bool { return e.Name == "page" }, c.browser.options.Timeouts.Action, "browserContext.waitForEvent")
	return mapWaiter(w, func(e Event) *Page { return e.Page })
}

// WaitForEvent waits for the next event of the context's pages that test accepts.
func (c *BrowserContext) WaitForEvent(test func(Event) bool, timeout ...time.Duration) *Waiter[Event] {
	t := c.browser.options.Timeouts.Action
	if len(timeout) > 0 {
		t = timeout[0]
	}
	return c.hub.state.waiter(test, t, "browserContext.waitForEvent")
}

// Close closes every page, and the context's session with its cookies and storage.
func (c *BrowserContext) Close() error {
	c.closed.Store(true)
	c.mu.Lock()
	pages := c.pages
	c.pages = nil
	c.mu.Unlock()
	for _, p := range pages {
		_ = p.Close()
	}
	if c.recordingHar.Load() {
		c.recordingHar.Store(false)
		if err := c.stopHar(); err != nil {
			return err
		}
	}
	if c.own {
		_, _ = c.browser.wire.call(newRequest("vs_session_close", c.sessionID))
		c.browser.forget(c)
	}
	return nil
}
