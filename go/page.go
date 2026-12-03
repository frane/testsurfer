package testsurfer

// Page: one web view in a context.

import (
	"fmt"
	"os"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// navResponseGrace is how long Goto waits for the stream reader to hand
// over the document's response.
const navResponseGrace = time.Second

// Page is one web view.
type Page struct {
	wire      *wire
	sessionID string
	context   *BrowserContext
	inputMode InputMode
	baseURL   string
	dpr       float64

	mu          sync.Mutex
	timeouts    Timeouts
	testIDAttr  string
	viewport    *Size
	token       string
	lastHref    string
	pointer     pointerState
	opener      *Page
	initScripts []string

	// idMu guards pageID; it is held while the web view opens.
	idMu   sync.Mutex
	pageID string

	closed atomic.Bool
	// events holds listeners, waiters, logs, routes and bindings (see events.go).
	events *eventState
	// hooks holds sockets, socket routes and workers (see hooks.go).
	hooks hookState
	// recorder holds the page's video, when the context records them.
	recorder recorder
}

func newPage(ctx *BrowserContext) *Page { return makePage(ctx, "", "about:blank") }

// adoptPage wraps a page the daemon opened on its own (a popup), already at url.
func adoptPage(ctx *BrowserContext, pageID, url string) *Page {
	p := makePage(ctx, pageID, url)
	p.register(pageID)
	return p
}

func makePage(ctx *BrowserContext, pageID, url string) *Page {
	o := ctx.browser.options
	var vp *Size
	if o.Viewport != nil {
		v := *o.Viewport
		vp = &v
	}
	return &Page{
		wire:       ctx.browser.wire,
		sessionID:  ctx.sessionID,
		context:    ctx,
		inputMode:  o.InputMode,
		baseURL:    o.BaseURL,
		dpr:        o.DeviceScaleFactor,
		timeouts:   o.Timeouts,
		testIDAttr: o.TestIDAttribute,
		viewport:   vp,
		lastHref:   url,
		pageID:     pageID,
		events:     newEventState(),
	}
}

func (p *Page) noteLocation(href string) {
	p.mu.Lock()
	p.lastHref = href
	p.mu.Unlock()
}

func (p *Page) currentTimeouts() Timeouts {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.timeouts
}

func (p *Page) testIDAttribute() string {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.testIDAttr
}

func (p *Page) setToken(t string) {
	p.mu.Lock()
	p.token = t
	p.mu.Unlock()
}

func (p *Page) currentToken() string {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.token == "" {
		return "0"
	}
	return p.token
}

// openID is the page id, or "" before the web view opens.
func (p *Page) openID() string {
	p.idMu.Lock()
	defer p.idMu.Unlock()
	return p.pageID
}

// ensureOpen returns the page id, opening a blank web view if the page has none yet.
func (p *Page) ensureOpen() (string, error) {
	p.idMu.Lock()
	defer p.idMu.Unlock()
	if p.pageID != "" {
		return p.pageID, nil
	}
	if p.closed.Load() {
		return "", newError(KindUsage, "Target page, context or browser has been closed")
	}
	id, err := p.openView("about:blank")
	if err != nil {
		return "", err
	}
	p.pageID = id
	return id, nil
}

// allInitScripts are the context's init scripts, then this page's.
func (p *Page) allInitScripts() []string {
	out := p.context.contextInitScripts()
	p.mu.Lock()
	defer p.mu.Unlock()
	return append(out, p.initScripts...)
}

// openView opens a web view at url, sized to the page's viewport. Init
// scripts must be in place before the first document, so a page with
// any opens blank, installs them, then loads.
func (p *Page) openView(url string) (string, error) {
	scripts := p.allInitScripts()
	first := url
	if len(scripts) > 0 {
		first = "about:blank"
	}
	resp, err := p.wire.call(newRequest("vs_open", first).flagValue("session", p.sessionID))
	if err != nil {
		return "", err
	}
	if len(resp.body) == 0 {
		return "", newError(KindDaemon, "vs_open returned no page id for %s", url)
	}
	id := resp.body[0]
	p.setToken(resp.token)
	p.register(id)
	if err := p.applyViewport(id); err != nil {
		return "", err
	}
	if rv := p.context.recordVideo; rv != nil {
		if err := p.beginVideo(id, rv); err != nil {
			return "", err
		}
	}
	for _, s := range scripts {
		if _, err := p.wire.call(newRequest("vs_init_script", id, s).flagValue("session", p.sessionID)); err != nil {
			return "", err
		}
	}
	if first != url {
		nav, err := p.wire.call(newRequest("vs_goto", id, url).flagValue("session", p.sessionID))
		if err != nil {
			return "", err
		}
		p.setToken(nav.token)
	}
	p.noteLocation(url)
	return id, nil
}

// register lets the context's event hub route this page's events here.
func (p *Page) register(pageID string) { p.context.hub.register(pageID, p) }

func (p *Page) applyViewport(pageID string) error {
	p.mu.Lock()
	vp := p.viewport
	p.mu.Unlock()
	if vp == nil {
		return nil
	}
	req := newRequest("vs_viewport", pageID, fmt.Sprintf("%dx%d", vp.Width, vp.Height)).
		flagValue("session", p.sessionID).
		flagValue("dpr", strconv.FormatFloat(p.dpr, 'f', -1, 64))
	_, err := p.wire.call(req)
	return err
}

func (p *Page) markClosed() { p.closed.Store(true) }

// closedByItself reports whether err came from a popup closing itself
// under the call: the daemon no longer knows the page, and its close
// event arrives within a second.
func (p *Page) closedByItself(err error) bool {
	e, ok := err.(*Error)
	if !ok || e.DaemonCode() != "NOT_FOUND" || !strings.Contains(e.Message, "page=") || p.Opener() == nil {
		return false
	}
	deadline := time.Now().Add(time.Second)
	for !p.IsClosed() && time.Now().Before(deadline) {
		time.Sleep(20 * time.Millisecond)
	}
	return p.IsClosed()
}

// installInitScript installs source as a document-start script, if the page has a web view.
func (p *Page) installInitScript(source string) error {
	if id := p.openID(); id != "" {
		_, err := p.wire.call(newRequest("vs_init_script", id, source).flagValue("session", p.sessionID))
		return err
	}
	return nil
}

// AddInitScript adds a script the page runs at the start of each later
// document, before its own scripts.
func (p *Page) AddInitScript(source string) error {
	p.mu.Lock()
	p.initScripts = append(p.initScripts, source)
	p.mu.Unlock()
	return p.installInitScript(source)
}

// Opener is the page that opened this one, for a popup; nil otherwise.
func (p *Page) Opener() *Page {
	p.mu.Lock()
	defer p.mu.Unlock()
	return p.opener
}

// Context is the context this page belongs to.
func (p *Page) Context() *BrowserContext { return p.context }

// resolveURL resolves url against the base URL, when there is one and url is relative.
func (p *Page) resolveURL(url string) string { return resolveAgainst(p.baseURL, url) }

// Goto navigates to url (relative to the base URL when one is set) and
// waits for it to load. It returns the main document's response, after
// redirects, in a context with events; nil otherwise.
func (p *Page) Goto(url string) (*Response, error) {
	url = p.resolveURL(url)
	events := p.context.events
	h := p.context.hub
	p.idMu.Lock()
	if p.closed.Load() {
		p.idMu.Unlock()
		return nil, newError(KindUsage, "page.goto: Target page, context or browser has been closed")
	}
	// With events, the page joins the hub before its document's
	// request, so open blank first.
	if p.pageID == "" && events {
		id, err := p.openView("about:blank")
		if err != nil {
			p.idMu.Unlock()
			return nil, err
		}
		p.pageID = id
		// Routes and extra headers set before the page existed hold requests now.
		if err := h.syncRouting(p.wire, p.sessionID); err != nil {
			p.idMu.Unlock()
			return nil, err
		}
	}
	id := p.pageID
	if id != "" {
		h.forgetNav(id)
		resp, err := p.wire.call(newRequest("vs_goto", id, url).flagValue("session", p.sessionID))
		if err != nil {
			p.idMu.Unlock()
			return nil, navigationError(url, err)
		}
		p.setToken(resp.token)
		p.noteLocation(url)
	} else {
		nid, err := p.openView(url)
		if err != nil {
			p.idMu.Unlock()
			return nil, navigationError(url, err)
		}
		p.pageID = nid
		id = nid
	}
	p.idMu.Unlock()
	// The engine reports the URL as loaded, which a redirect changes.
	if v, err := p.engineCall("location.href", ""); err == nil {
		if href, ok := v.(string); ok {
			p.noteLocation(href)
		}
	}
	if !events || strings.HasPrefix(url, "about:") || strings.HasPrefix(url, "data:") {
		return nil, nil
	}
	// The response line is on the stream before the load ends; the
	// reader may not have handed it over yet.
	deadline := time.Now().Add(navResponseGrace)
	for {
		if r := h.lastNavFor(id); r != nil {
			return r, nil
		}
		if !time.Now().Before(deadline) {
			return nil, nil
		}
		time.Sleep(5 * time.Millisecond)
	}
}

// SetExtraHTTPHeaders sets headers every later request of the page carries.
func (p *Page) SetExtraHTTPHeaders(headers map[string]string) error {
	h := Headers{}
	for k, v := range headers {
		h[strings.ToLower(k)] = v
	}
	p.events.setExtraHeaders(h)
	return p.context.hub.syncRouting(p.context.browser.wire, p.context.sessionID)
}

// URL is the page's URL as of the last call into it (actions, reads
// and navigations all refresh it), as Playwright's page.url().
func (p *Page) URL() string {
	p.mu.Lock()
	href := p.lastHref
	p.mu.Unlock()
	// WebKit percent-encodes data: URLs; show them as written.
	if strings.HasPrefix(href, "data:") {
		return percentDecode(href)
	}
	return href
}

// Title is the document's title.
func (p *Page) Title() (string, error) { return As[string](p.Evaluate("document.title")) }

// Content is the document's HTML, doctype included.
func (p *Page) Content() (string, error) {
	return As[string](p.Evaluate("(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()"))
}

// SetContent replaces the document with html; its scripts run. On an
// http(s) page the document is rewritten in place, keeping its origin;
// otherwise the page loads the HTML as a data: URL.
func (p *Page) SetContent(html string) error {
	here := ""
	if p.openID() != "" {
		here = p.URL()
	}
	if strings.HasPrefix(here, "http:") || strings.HasPrefix(here, "https:") {
		script := "(document.open(), document.write(" + jsString(html) + "), document.close(), 'ok')"
		if _, err := p.Evaluate(script); err != nil {
			return err
		}
		return p.WaitForFunction("document.readyState === 'complete'", p.currentTimeouts().Navigation)
	}
	_, err := p.Goto("data:text/html;charset=utf-8," + percentEncode(html))
	return err
}

// evalBody wraps expression so a function source is called with the argument.
func evalBody(expression, encodedArg string) string {
	return "(function(){var v=(" + expression + ");return typeof v==='function'?v(E.des(" + encodedArg + ")):v;})()"
}

// Evaluate runs expression in the page: an expression, or a function
// source called with arg (at most one). Promises are awaited. The
// result comes back as plain JSON values (see As for typed results).
func (p *Page) Evaluate(expression string, arg ...any) (any, error) {
	a, err := encodedArg("page.evaluate", arg)
	if err != nil {
		return nil, err
	}
	return p.engineCall(evalBody(expression, a), "")
}

// WaitForFunction polls expression until it is truthy.
func (p *Page) WaitForFunction(expression string, timeout time.Duration) error {
	deadline := time.Now().Add(timeout)
	for {
		v, err := p.Evaluate(expression)
		if err != nil {
			return err
		}
		if truthy(v) {
			return nil
		}
		if !time.Now().Before(deadline) {
			return newError(KindTimeout, "page.waitForFunction: Timeout %dms exceeded.", timeout.Milliseconds())
		}
		time.Sleep(16 * time.Millisecond)
	}
}

// WaitForTimeout waits for d. Prefer a web-first assertion: it waits only as long as it must.
func (p *Page) WaitForTimeout(d time.Duration) { time.Sleep(d) }

// SetViewportSize resizes the page.
func (p *Page) SetViewportSize(width, height int) error {
	p.mu.Lock()
	p.viewport = &Size{width, height}
	p.mu.Unlock()
	if id := p.openID(); id != "" {
		return p.applyViewport(id)
	}
	return nil
}

// ViewportSize is the page size in CSS pixels, when one is set.
func (p *Page) ViewportSize() *Size {
	p.mu.Lock()
	defer p.mu.Unlock()
	if p.viewport == nil {
		return nil
	}
	v := *p.viewport
	return &v
}

// SetDefaultTimeout changes how long this page's actions wait.
func (p *Page) SetDefaultTimeout(action time.Duration) {
	p.mu.Lock()
	p.timeouts.Action = action
	p.mu.Unlock()
}

// SetDefaultNavigationTimeout changes how long this page's navigations wait.
func (p *Page) SetDefaultNavigationTimeout(navigation time.Duration) {
	p.mu.Lock()
	p.timeouts.Navigation = navigation
	p.mu.Unlock()
}

// PageScreenshotOptions are the options of Page.Screenshot.
type PageScreenshotOptions struct {
	// FullPage takes the whole scrollable page instead of the viewport.
	FullPage bool
	// Clip crops the viewport to a rectangle in CSS pixels.
	Clip *BoundingBox
}

// Screenshot is a PNG of the viewport (or the whole page with
// FullPage), at the page's device scale factor.
func (p *Page) Screenshot(options ...PageScreenshotOptions) ([]byte, error) {
	o := firstOr(options)
	return p.capture(o.FullPage, o.Clip)
}

func (p *Page) capture(fullPage bool, clip *BoundingBox) ([]byte, error) {
	id, err := p.ensureOpen()
	if err != nil {
		return nil, err
	}
	// At the page's own devicePixelRatio, which the screen may fix.
	req := newRequest("vs_capture", id).flagValue("session", p.sessionID).flagValue("scale", "device")
	if fullPage {
		req.flag("full-page")
	}
	if clip != nil {
		req.flagValue("clip", fmtNum(clip.X)+","+fmtNum(clip.Y)+","+fmtNum(clip.Width)+","+fmtNum(clip.Height))
	}
	resp, err := p.wire.call(req)
	if err != nil {
		return nil, err
	}
	return readCapture(resp.body)
}

// Close closes the page's web view.
func (p *Page) Close() error {
	p.closed.Store(true)
	p.idMu.Lock()
	id := p.pageID
	p.pageID = ""
	p.idMu.Unlock()
	if id != "" {
		p.finishVideo(id)
		_, _ = p.wire.call(newRequest("vs_close", id).flagValue("session", p.sessionID))
	}
	return nil
}

// IsClosed reports whether the page is closed.
func (p *Page) IsClosed() bool { return p.closed.Load() }

// --- locators --------------------------------------------------------

func (p *Page) root(q *query) *Locator { return newLocator(p, chain{stepOf(q)}) }

// Locator finds elements by a Playwright selector (CSS, text=, role=, >> chains, ...).
func (p *Page) Locator(selector string) *Locator { return newLocator(p, selectorSteps(selector)) }

// GetByRole finds elements by ARIA role and options, as getByRole.
func (p *Page) GetByRole(role string, options ...ByRole) *Locator {
	return p.root(roleQuery(role, firstOr(options)))
}

// TextOptions are the options of the GetByText family: Exact matches
// the whole text, case-sensitively.
type TextOptions struct {
	Exact bool
}

// GetByText finds elements containing text (a case-insensitive
// substring; a pattern as given; with Exact, the whole text).
func (p *Page) GetByText(text any, options ...TextOptions) *Locator {
	return p.root(textQuery(qText, "", "", text, firstOr(options).Exact))
}

// GetByLabel finds form controls by their label (or aria-label, aria-labelledby).
func (p *Page) GetByLabel(text any, options ...TextOptions) *Locator {
	return p.root(textQuery(qLabel, "", "", text, firstOr(options).Exact))
}

// GetByPlaceholder finds inputs by their placeholder.
func (p *Page) GetByPlaceholder(text any, options ...TextOptions) *Locator {
	return p.root(textQuery(qAttr, "getByPlaceholder", "placeholder", text, firstOr(options).Exact))
}

// GetByAltText finds elements by their alt text.
func (p *Page) GetByAltText(text any, options ...TextOptions) *Locator {
	return p.root(textQuery(qAttr, "getByAltText", "alt", text, firstOr(options).Exact))
}

// GetByTitle finds elements by their title attribute.
func (p *Page) GetByTitle(text any, options ...TextOptions) *Locator {
	return p.root(textQuery(qAttr, "getByTitle", "title", text, firstOr(options).Exact))
}

// GetByTestId finds elements by test id (data-testid, or the launch option's attribute).
func (p *Page) GetByTestId(id any) *Locator {
	return p.root(textQuery(qAttr, "getByTestId", p.testIDAttribute(), id, true))
}

// roleQuery builds a role query; a name of the wrong type makes it fail on use.
func roleQuery(role string, o ByRole) *query {
	opts := roleOpts{ByRole: o}
	if o.Name != nil {
		t, err := toTextMatch(o.Name)
		if err != nil {
			return invalidQuery("getByRole("+quote(role)+")", err.Error())
		}
		opts.name = &t
	}
	return &query{kind: qRole, role: role, opts: opts}
}

// textQuery builds a text, label or attribute query.
func textQuery(kind queryKind, method, attr string, text any, exact bool) *query {
	t, err := toTextMatch(text)
	if err != nil {
		return invalidQuery(fmt.Sprintf("%v", text), err.Error())
	}
	return &query{kind: kind, method: method, attr: attr, text: t, exact: exact}
}

func truthy(v any) bool {
	switch x := v.(type) {
	case nil:
		return false
	case bool:
		return x
	case float64:
		return x != 0 && x == x
	case string:
		return x != ""
	}
	return true
}

// navigationError is a navigation failure as Playwright reports one.
func navigationError(url string, err error) error {
	e, ok := err.(*Error)
	if !ok {
		return err
	}
	if e.Kind == KindDaemon && e.DaemonCode() == "TIMEOUT" {
		return newError(KindTimeout, "page.goto: Timeout exceeded navigating to \"%s\"", url)
	}
	return &Error{Kind: e.Kind, Message: fmt.Sprintf("page.goto: %s navigating to \"%s\"", e.Message, url)}
}

// readCapture reads the PNG a vs_capture wrote: its body's first line is the file.
func readCapture(body []string) ([]byte, error) {
	if len(body) == 0 || strings.TrimSpace(body[0]) == "" {
		return nil, newError(KindDaemon, "vs_capture returned no path")
	}
	data, err := os.ReadFile(strings.TrimSpace(body[0]))
	if err != nil {
		return nil, newError(KindConnection, "vibesurfer daemon: %v", err)
	}
	return data, nil
}

// resolveAgainst resolves url against base, when there is one and url is relative.
func resolveAgainst(base, url string) string {
	if base != "" && !strings.Contains(url, "://") && !strings.HasPrefix(url, "data:") && !strings.HasPrefix(url, "about:") {
		return joinURL(base, url)
	}
	return url
}

// joinURL resolves path against base, as a browser resolves a link.
func joinURL(base, path string) string {
	i := strings.Index(base, "://")
	if i < 0 {
		return path
	}
	start := i + 3
	schemeHost, basePath := base, "/"
	if slash := strings.Index(base[start:], "/"); slash >= 0 {
		schemeHost, basePath = base[:start+slash], base[start+slash:]
	}
	if strings.HasPrefix(path, "/") {
		return schemeHost + path
	}
	if strings.HasPrefix(path, "?") || strings.HasPrefix(path, "#") {
		cut := strings.Index(basePath, path[:1])
		if cut < 0 {
			cut = len(basePath)
		}
		return schemeHost + basePath[:cut] + path
	}
	dir := basePath[:strings.LastIndex(basePath, "/")+1]
	return schemeHost + dir + path
}

func percentEncode(s string) string {
	var b strings.Builder
	for i := 0; i < len(s); i++ {
		c := s[i]
		if c < 128 && (('a' <= c && c <= 'z') || ('A' <= c && c <= 'Z') || ('0' <= c && c <= '9') || strings.IndexByte("-_.!~*'()", c) >= 0) {
			b.WriteByte(c)
		} else {
			fmt.Fprintf(&b, "%%%02X", c)
		}
	}
	return b.String()
}

func percentDecode(s string) string {
	out := make([]byte, 0, len(s))
	for i := 0; i < len(s); i++ {
		if s[i] == '%' && i+2 < len(s) {
			if b, err := strconv.ParseUint(s[i+1:i+3], 16, 8); err == nil {
				out = append(out, byte(b))
				i += 2
				continue
			}
		}
		out = append(out, s[i])
	}
	return string(out)
}

// fmtNum prints a number as Rust's f64 Display does: 100, 0.5.
func fmtNum(v float64) string { return strconv.FormatFloat(v, 'f', -1, 64) }
