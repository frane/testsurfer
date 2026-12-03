package testsurfer

// HAR files: recorded and replayed by the daemon's proxy (vs_net_har),
// and Playwright traces, recorded by the daemon (vs_trace).

// RecordHar writes the context's exchanges to a HAR when it closes.
type RecordHar struct {
	// Path is a .har file, or a .zip that keeps the bodies beside it.
	Path string
	// URLFilter keeps only URLs matching this glob.
	URLFilter string
	// Content says whether to embed, attach or omit the bodies.
	Content string
}

// HarNotFound says what RouteFromHAR does with a request the HAR has no entry for.
type HarNotFound int

const (
	HarAbort HarNotFound = iota
	HarFallback
)

// RouteFromHAROptions are the options of RouteFromHAR.
type RouteFromHAROptions struct {
	// URL limits the replay to URLs matching this glob.
	URL      string
	NotFound HarNotFound
}

func (c *BrowserContext) har(req *request) error {
	_, err := c.browser.wire.call(req.flagValue("session", c.sessionID))
	return err
}

func (c *BrowserContext) startHar(rec *RecordHar) error {
	req := newRequest("vs_net_har", "record", rec.Path)
	if rec.URLFilter != "" {
		req.flagValue("url-filter", rec.URLFilter)
	}
	if rec.Content != "" {
		req.flagValue("content", rec.Content)
	}
	return c.har(req)
}

// stopHar writes the HAR the context is recording (closing it does too).
func (c *BrowserContext) stopHar() error { return c.har(newRequest("vs_net_har", "stop")) }

// RouteFromHAR answers the context's requests from a HAR file, before any route.
func (c *BrowserContext) RouteFromHAR(path string, options ...RouteFromHAROptions) error {
	o := firstOr(options)
	req := newRequest("vs_net_har", "replay", path)
	if o.URL != "" {
		req.flagValue("url", o.URL)
	}
	if o.NotFound == HarFallback {
		req.flagValue("not-found", "fallback")
	}
	return c.har(req)
}

// RouteFromHAR answers requests from a HAR file, before any route. The
// daemon replays per session, so the page's context answers from it too.
func (p *Page) RouteFromHAR(path string, options ...RouteFromHAROptions) error {
	return p.context.RouteFromHAR(path, options...)
}

// TraceOptions are the options of Tracing.Start.
type TraceOptions struct {
	// Screenshots takes a screenshot after each action.
	Screenshots bool
	// Snapshots keeps the DOM before and after each action, for the viewer to replay.
	Snapshots bool
	Title     string
}

// Tracing is a context's tracing (Playwright's context.tracing).
type Tracing struct{ ctx *BrowserContext }

func (t *Tracing) call(req *request) error { return t.ctx.har(req) }

// Start starts recording a trace.
func (t *Tracing) Start(options ...TraceOptions) error {
	o := firstOr(options)
	req := newRequest("vs_trace", "start")
	if o.Screenshots {
		req.flag("screenshots")
	}
	if o.Snapshots {
		req.flag("snapshots")
	}
	if o.Title != "" {
		req.flagValue("title", o.Title)
	}
	return t.call(req)
}

// Stop writes the trace zip (open it with npx playwright show-trace) and stops.
func (t *Tracing) Stop(path string) error { return t.call(newRequest("vs_trace", "stop", path)) }

// StopChunk writes the trace so far to path and goes on with a new chunk.
func (t *Tracing) StopChunk(path string) error { return t.call(newRequest("vs_trace", "chunk", path)) }

// Group nests the calls until GroupEnd under name.
func (t *Tracing) Group(name string) error { return t.call(newRequest("vs_trace", "group", name)) }

// GroupEnd ends the group Group started.
func (t *Tracing) GroupEnd() error { return t.call(newRequest("vs_trace", "group-end")) }

// Tracing traces the context's actions, screenshots and network.
func (c *BrowserContext) Tracing() *Tracing { return &Tracing{ctx: c} }
