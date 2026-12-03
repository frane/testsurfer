package testsurfer

// Events: what a context's pages report, read from one stream.
//
// vibesurfer puts everything on the session's vs_net_poll stream:
// network traffic, popups, closes and dialogs, and the page events its
// shims record (console, page errors, the document lifecycle, binding
// calls). A context reads it in one goroutine and hands each event to
// its page's listeners, waiters, logs, routes and bindings.

import (
	"encoding/base64"
	"fmt"
	"strconv"
	"strings"
	"sync"
	"sync/atomic"
	"time"
)

// pollWaitMs is how long a stream read blocks in the daemon when nothing happens.
const pollWaitMs = 1000

// Kept per page, as Playwright keeps them.
const (
	consoleCap = 200
	requestCap = 100
)

// ConsoleMessage is a console message from the page.
type ConsoleMessage struct {
	kind   string
	text   string
	args   []any
	worker *Worker
}

// Type is log, info, warning, error or debug.
func (m *ConsoleMessage) Type() string { return m.kind }
func (m *ConsoleMessage) Text() string { return m.text }

// Args are the arguments as JSON values (nil for what JSON cannot hold).
func (m *ConsoleMessage) Args() []any { return m.args }

// Worker is the worker that logged the message, when a worker did.
func (m *ConsoleMessage) Worker() *Worker { return m.worker }

// PageError is an uncaught error in the page.
type PageError struct {
	Name    string
	Message string
	Stack   string
}

func (e *PageError) Error() string { return e.Name + ": " + e.Message }

// Dialog is an alert, confirm or prompt the page opened. Answer it, or it is dismissed.
type Dialog struct {
	id           uint64
	kind         string
	message      string
	defaultValue string
	wire         *wire
	sessionID    string
	answered     atomic.Bool
}

// Type is alert, confirm, prompt or beforeunload.
func (d *Dialog) Type() string    { return d.kind }
func (d *Dialog) Message() string { return d.message }

// DefaultValue is a prompt's default text.
func (d *Dialog) DefaultValue() string { return d.defaultValue }

func (d *Dialog) answer(accept bool, text *string) error {
	if d.answered.Swap(true) {
		return newError(KindUsage, "Cannot accept dialog which is already handled!")
	}
	verb := "dismiss"
	if accept {
		verb = "accept"
	}
	req := newRequest("vs_net_dialog", strconv.FormatUint(d.id, 10), verb).flagValue("session", d.sessionID)
	if text != nil {
		req.flagValue("text", *text)
	}
	_, err := d.wire.call(req)
	return err
}

// Accept accepts the dialog (OK); a prompt gets text, or its default.
func (d *Dialog) Accept(text ...string) error {
	if len(text) > 0 {
		return d.answer(true, &text[0])
	}
	return d.answer(true, nil)
}

// Dismiss dismisses the dialog (Cancel).
func (d *Dialog) Dismiss() error { return d.answer(false, nil) }

// Event is something a page reported. Name is its Playwright name
// (console, pageerror, request, response, requestfinished,
// requestfailed, popup, page, dialog, framenavigated, domcontentloaded,
// load, close, crash, download, websocket, worker, filechooser, other);
// the field that goes with it is set.
type Event struct {
	Name        string
	Console     *ConsoleMessage
	PageError   *PageError
	Request     *Request
	Response    *Response
	Page        *Page
	Dialog      *Dialog
	URL         string
	Download    *Download
	WebSocket   *WebSocket
	Worker      *Worker
	FileChooser *FileChooser
	// Data is a WebSocket, worker or file chooser event as the shims report it (Name other).
	Data map[string]any
}

type waiterEntry struct {
	test func(Event) bool
	ch   chan Event
	done atomic.Bool
}

type routeEntry struct {
	matcher *urlMatcher
	handler func(*Route) error
	// times is the runs left; 0 for unlimited.
	times   int
	limited bool
}

type dialogEntry struct {
	handler func(*Dialog) error
	once    bool
}

type listenerEntry struct {
	id uint64
	f  func(Event)
}

// eventState holds one page's (or the context's) listeners, waiters, logs and handlers.
type eventState struct {
	mu           sync.Mutex
	listeners    []listenerEntry
	waiters      []*waiterEntry
	dialogs      []dialogEntry
	bindings     map[string]func([]any) (any, error)
	routes       []*routeEntry
	console      []*ConsoleMessage
	errors       []*PageError
	requests     []*Request
	extraHeaders Headers
}

func newEventState() *eventState {
	return &eventState{bindings: map[string]func([]any) (any, error){}, extraHeaders: Headers{}}
}

var nextID atomic.Uint64

// deliver hands e to waiters (once) and listeners.
func (s *eventState) deliver(e Event) {
	s.mu.Lock()
	keep := s.waiters[:0]
	for _, w := range s.waiters {
		if w.done.Load() {
			continue
		}
		if w.test(e) {
			w.done.Store(true)
			w.ch <- e
		} else {
			keep = append(keep, w)
		}
	}
	s.waiters = keep
	listeners := make([]func(Event), len(s.listeners))
	for i, l := range s.listeners {
		listeners[i] = l.f
	}
	s.mu.Unlock()
	for _, l := range listeners {
		l(e)
	}
}

// Waiter waits for something that a later action causes. Create it
// before the action, then call Wait.
type Waiter[T any] struct {
	wait func() (T, error)
	once sync.Once
	val  T
	err  error
}

// Wait blocks until the awaited thing happens or the waiter times out.
func (w *Waiter[T]) Wait() (T, error) {
	w.once.Do(func() { w.val, w.err = w.wait() })
	return w.val, w.err
}

// waiter registers test on s; its Wait fails after timeout (zero: no limit).
func (s *eventState) waiter(test func(Event) bool, timeout time.Duration, what string) *Waiter[Event] {
	w := &waiterEntry{test: test, ch: make(chan Event, 1)}
	s.mu.Lock()
	s.waiters = append(s.waiters, w)
	s.mu.Unlock()
	return &Waiter[Event]{wait: func() (Event, error) {
		if timeout <= 0 {
			return <-w.ch, nil
		}
		t := time.NewTimer(timeout)
		defer t.Stop()
		select {
		case e := <-w.ch:
			return e, nil
		case <-t.C:
			w.done.Store(true)
			return Event{}, newError(KindTimeout, "%s: Timeout %dms exceeded while waiting for event", what, timeout.Milliseconds())
		}
	}}
}

// mapWaiter turns a Waiter[Event] into one for the event's payload.
func mapWaiter[T any](w *Waiter[Event], f func(Event) T) *Waiter[T] {
	return &Waiter[T]{wait: func() (T, error) {
		e, err := w.Wait()
		if err != nil {
			var zero T
			return zero, err
		}
		return f(e), nil
	}}
}

func (s *eventState) addRoute(m *urlMatcher, h func(*Route) error, times int) {
	s.mu.Lock()
	s.routes = append(s.routes, &routeEntry{matcher: m, handler: h, times: times, limited: times > 0})
	s.mu.Unlock()
}

func (s *eventState) clearRoutes() {
	s.mu.Lock()
	s.routes = nil
	s.mu.Unlock()
}

func (s *eventState) hasRoutes() bool {
	s.mu.Lock()
	defer s.mu.Unlock()
	return len(s.routes) > 0
}

func (s *eventState) addBinding(name string, f func([]any) (any, error)) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	if _, ok := s.bindings[name]; ok {
		return newError(KindUsage, "Function \"%s\" has been already registered", name)
	}
	s.bindings[name] = f
	return nil
}

func (s *eventState) binding(name string) func([]any) (any, error) {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.bindings[name]
}

func (s *eventState) addDialogHandler(h func(*Dialog) error, once bool) {
	s.mu.Lock()
	s.dialogs = append(s.dialogs, dialogEntry{h, once})
	s.mu.Unlock()
}

func (s *eventState) addListener(f func(Event)) uint64 {
	id := nextID.Add(1)
	s.mu.Lock()
	s.listeners = append(s.listeners, listenerEntry{id, f})
	s.mu.Unlock()
	return id
}

func (s *eventState) removeListener(id uint64) {
	s.mu.Lock()
	defer s.mu.Unlock()
	for i, l := range s.listeners {
		if l.id == id {
			s.listeners = append(s.listeners[:i], s.listeners[i+1:]...)
			return
		}
	}
}

func (s *eventState) setExtraHeaders(h Headers) {
	s.mu.Lock()
	s.extraHeaders = h
	s.mu.Unlock()
}

func (s *eventState) headers() Headers {
	s.mu.Lock()
	defer s.mu.Unlock()
	return s.extraHeaders.clone()
}

// pickRoutes takes the routes matching url, later ones first (as in
// Playwright), counting down limited ones.
func (s *eventState) pickRoutes(url string) []func(*Route) error {
	s.mu.Lock()
	defer s.mu.Unlock()
	var picked []func(*Route) error
	for i := len(s.routes) - 1; i >= 0; i-- {
		r := s.routes[i]
		if r.matcher.matches(url) && !(r.limited && r.times == 0) {
			if r.limited {
				r.times--
			}
			picked = append(picked, r.handler)
		}
	}
	kept := s.routes[:0]
	for _, r := range s.routes {
		if !(r.limited && r.times == 0) {
			kept = append(kept, r)
		}
	}
	s.routes = kept
	return picked
}

type requestRecord struct {
	request *Request
	owners  []string
}

// hub is the context side: its pages by id, the requests in flight, routing.
type hub struct {
	mu    sync.Mutex
	pages map[string]*Page
	// popups get their own navigation request only.
	popups map[string]bool
	// pendingPopup is the popup whose navigation request comes next.
	pendingPopup string
	requests     map[uint64]requestRecord
	// redirects maps where a redirect leads to the request that redirected.
	redirects map[string]*Request
	// lastNav is each page's last main-document response (what Goto returns).
	lastNav map[string]*Response
	routing atomic.Bool
	// routingMu orders the on/off switches sent to the daemon.
	routingMu sync.Mutex
	state     *eventState
}

func newHub() *hub {
	return &hub{pages: map[string]*Page{}, popups: map[string]bool{}, requests: map[uint64]requestRecord{},
		redirects: map[string]*Request{}, lastNav: map[string]*Response{}, state: newEventState()}
}

func (h *hub) register(pageID string, p *Page) {
	h.mu.Lock()
	h.pages[pageID] = p
	h.mu.Unlock()
}

func (h *hub) page(id string) *Page {
	h.mu.Lock()
	defer h.mu.Unlock()
	return h.pages[id]
}

func (h *hub) forgetNav(id string) {
	h.mu.Lock()
	delete(h.lastNav, id)
	h.mu.Unlock()
}

func (h *hub) lastNavFor(id string) *Response {
	h.mu.Lock()
	defer h.mu.Unlock()
	return h.lastNav[id]
}

type ownedPage struct {
	id   string
	page *Page
}

// netPages are the pages that get session-wide network events: every non-popup page.
func (h *hub) netPages() []ownedPage {
	h.mu.Lock()
	defer h.mu.Unlock()
	var out []ownedPage
	for _, id := range sortedKeys(h.pages) {
		if !h.popups[id] {
			out = append(out, ownedPage{id, h.pages[id]})
		}
	}
	return out
}

func (h *hub) allPages() []*Page {
	h.mu.Lock()
	defer h.mu.Unlock()
	out := make([]*Page, 0, len(h.pages))
	for _, p := range h.pages {
		out = append(out, p)
	}
	return out
}

func (h *hub) anyRoutes() bool {
	for _, p := range h.allPages() {
		if p.events.hasRoutes() {
			return true
		}
	}
	return h.state.hasRoutes()
}

func (h *hub) anyExtraHeaders() bool {
	for _, p := range h.allPages() {
		if len(p.events.headers()) > 0 {
			return true
		}
	}
	return len(h.state.headers()) > 0
}

// extraHeaders are the context's extra headers, then the pages'.
func (h *hub) extraHeaders(owners []ownedPage) Headers {
	out := h.state.headers()
	for _, o := range owners {
		for k, v := range o.page.events.headers() {
			out[k] = v
		}
	}
	return out
}

// syncRouting holds requests while any route or extra header exists.
func (h *hub) syncRouting(w *wire, sessionID string) error {
	h.routingMu.Lock()
	defer h.routingMu.Unlock()
	want := h.anyRoutes() || h.anyExtraHeaders()
	if h.routing.Swap(want) != want {
		state := "off"
		if want {
			state = "on"
		}
		if _, err := w.call(newRequest("vs_net_route", state).flagValue("session", sessionID)); err != nil {
			return err
		}
	}
	return nil
}

// startEvents starts reading the context's stream.
func startEvents(ctx *BrowserContext) {
	go func() {
		for !ctx.closed.Load() && !ctx.browser.closed.Load() {
			req := newRequest("vs_net_poll").flagValue("session", ctx.sessionID).flagValue("wait-ms", strconv.Itoa(pollWaitMs))
			resp, err := ctx.browser.wire.call(req)
			if err != nil {
				time.Sleep(100 * time.Millisecond)
				continue
			}
			for _, ev := range parseStream(resp.body) {
				dispatch(ctx, ev)
			}
		}
	}()
}

func dispatch(ctx *BrowserContext, ev *streamEvent) {
	h := ctx.hub
	switch ev.kind {
	case evEv:
		if p := h.page(ev.page); p != nil {
			for _, e := range ev.events {
				if m, ok := e.(map[string]any); ok {
					pageEvent(p, m)
				}
			}
		}
	case evReq:
		// A popup's own navigation goes to the popup; the rest to every other page.
		var owners []ownedPage
		if ev.nav && ev.mainFrame {
			h.mu.Lock()
			popup := h.pendingPopup
			h.pendingPopup = ""
			h.mu.Unlock()
			if popup != "" {
				if p := h.page(popup); p != nil {
					owners = []ownedPage{{popup, p}}
				}
			}
		}
		if owners == nil {
			owners = h.netPages()
		}
		// Extra headers are part of the request, as handlers and listeners see it.
		extra := h.extraHeaders(owners)
		extended := len(extra) > 0
		for k, v := range extra {
			ev.headers[k] = v
		}
		// A hop of a redirect already reported: linked, and let through without routes.
		h.mu.Lock()
		from := h.redirects[ev.url]
		delete(h.redirects, ev.url)
		h.mu.Unlock()
		r := &Request{id: ev.id, url: ev.url, method: ev.method, headers: ev.headers, postData: ev.body,
			resourceType: ev.reqType, navigation: ev.nav, mainFrame: ev.mainFrame,
			wire: ctx.browser.wire, sessionID: ctx.sessionID, redirectedFrom: from}
		onRequest(ctx, r, from, owners, extended)
	case evRes:
		onResponse(h, ev)
	case evFin:
		h.mu.Lock()
		rec, ok := h.requests[ev.id]
		delete(h.requests, ev.id)
		h.mu.Unlock()
		if ok {
			deliverTo(h, rec.owners, Event{Name: "requestfinished", Request: rec.request})
		}
	case evFail:
		h.mu.Lock()
		rec, ok := h.requests[ev.id]
		delete(h.requests, ev.id)
		h.mu.Unlock()
		if ok {
			rec.request.mu.Lock()
			if rec.request.failure == "" {
				rec.request.failure = ev.errText
			}
			rec.request.mu.Unlock()
			deliverTo(h, rec.owners, Event{Name: "requestfailed", Request: rec.request})
		}
	case evPage:
		onPopup(ctx, ev.opener, ev.page, ev.url)
	case evClose:
		if p := h.page(ev.page); p != nil {
			p.markClosed()
			p.events.deliver(Event{Name: "close"})
		}
	case evCrash:
		if p := h.page(ev.page); p != nil {
			p.events.deliver(Event{Name: "crash"})
		}
	case evDialog:
		d := &Dialog{id: ev.id, kind: ev.dialog, message: ev.message, defaultValue: ev.def,
			wire: ctx.browser.wire, sessionID: ctx.sessionID}
		if p := h.page(ev.page); p != nil {
			onDialog(p, d)
		}
	case evDownload:
		p := h.page(ev.page)
		if p == nil {
			return
		}
		d := &Download{page: p, id: ev.id, filename: ev.filename, size: ev.size, mime: ev.mime, url: ev.url, failure: ev.failure}
		p.events.deliver(Event{Name: "download", Download: d})
	case evSw:
		serviceWorkerResponse(ctx, ev.info)
	}
}

// onRequest links a new request to the redirect it continues, keeps it,
// delivers it to its pages and the context, then routes it when routing is on.
func onRequest(ctx *BrowserContext, r *Request, from *Request, owners []ownedPage, extended bool) {
	h := ctx.hub
	if from != nil {
		from.mu.Lock()
		from.redirectedTo = r
		from.mu.Unlock()
	}
	ids := make([]string, len(owners))
	for i, o := range owners {
		ids[i] = o.id
	}
	h.mu.Lock()
	h.requests[r.id] = requestRecord{r, ids}
	h.mu.Unlock()
	for _, o := range owners {
		s := o.page.events
		s.mu.Lock()
		s.requests = append(s.requests, r)
		if len(s.requests) > requestCap {
			s.requests = s.requests[1:]
		}
		s.mu.Unlock()
		s.deliver(Event{Name: "request", Request: r})
	}
	h.state.deliver(Event{Name: "request", Request: r})
	if h.routing.Load() {
		var pages []*Page
		if from == nil {
			for _, o := range owners {
				pages = append(pages, o.page)
			}
		}
		go routeRequest(ctx, r, pages, from != nil, extended)
	}
}

// onResponse attaches a response to its request, notes it as a redirect
// or a page's last navigation, and delivers it.
func onResponse(h *hub, ev *streamEvent) {
	h.mu.Lock()
	rec, ok := h.requests[ev.id]
	h.mu.Unlock()
	if !ok {
		return
	}
	resp := &Response{id: ev.id, url: ev.url, status: ev.status, statusText: ev.reason, headers: ev.headers, request: rec.request}
	rec.request.mu.Lock()
	rec.request.response = resp
	rec.request.mu.Unlock()
	if ev.status >= 300 && ev.status < 400 {
		if loc, ok := resp.Header("location"); ok {
			next := resolveAgainst(resp.url, loc)
			h.mu.Lock()
			h.redirects[next] = rec.request
			h.mu.Unlock()
		}
	} else if rec.request.navigation && rec.request.mainFrame {
		h.mu.Lock()
		for _, o := range rec.owners {
			h.lastNav[o] = resp
		}
		h.mu.Unlock()
	}
	deliverTo(h, rec.owners, Event{Name: "response", Response: resp})
}

// onPopup adopts a page the daemon opened as a popup, links it to its
// opener, and delivers it to the opener and the context.
func onPopup(ctx *BrowserContext, opener, page, url string) {
	h := ctx.hub
	popup := adoptPage(ctx, page, url)
	h.mu.Lock()
	h.popups[page] = true
	h.pendingPopup = page
	h.mu.Unlock()
	ctx.remember(popup)
	if o := h.page(opener); o != nil {
		popup.mu.Lock()
		popup.opener = o
		popup.mu.Unlock()
		o.events.deliver(Event{Name: "popup", Page: popup})
	}
	h.state.deliver(Event{Name: "page", Page: popup})
}

// onDialog delivers a dialog on p, then has the page's first dialog
// handler answer it, or dismisses it when it has none.
func onDialog(p *Page, d *Dialog) {
	s := p.events
	s.mu.Lock()
	var handler func(*Dialog) error
	if len(s.dialogs) > 0 {
		handler = s.dialogs[0].handler
		if s.dialogs[0].once {
			s.dialogs = s.dialogs[1:]
		}
	}
	s.mu.Unlock()
	s.deliver(Event{Name: "dialog", Dialog: d})
	go func() {
		if handler != nil {
			_ = handler(d)
		} else {
			// No handler: dismissed, as Playwright does.
			_ = d.Dismiss()
		}
	}()
}

// swSeq numbers service worker requests apart from the proxy's.
var swSeq atomic.Uint64

func init() { swSeq.Store(1 << 62) }

// serviceWorkerResponse reports a response a service worker built: a
// request and its response, body included, for every non-popup page
// (the page never asked the network for it).
func serviceWorkerResponse(ctx *BrowserContext, info map[string]any) {
	text := func(k string) string { s, _ := info[k].(string); return s }
	headers := func(k string) Headers {
		out := Headers{}
		arr, _ := info[k].([]any)
		for _, p := range arr {
			kv, ok := p.([]any)
			if !ok || len(kv) < 2 {
				continue
			}
			name, ok1 := kv[0].(string)
			val, ok2 := kv[1].(string)
			if ok1 && ok2 {
				out[strings.ToLower(name)] = val
			}
		}
		return out
	}
	h := ctx.hub
	id := swSeq.Add(1)
	r := &Request{id: id, url: text("url"), method: text("method"), headers: headers("headers"), resourceType: "fetch",
		mainFrame: true, wire: ctx.browser.wire, sessionID: ctx.sessionID}
	status := 200
	if s, ok := info["status"].(float64); ok {
		status = int(s)
	}
	body, _ := base64.StdEncoding.DecodeString(text("body"))
	resp := &Response{id: id, url: text("url"), status: status, statusText: text("statusText"), headers: headers("responseHeaders"),
		fromServiceWorker: true, request: r, body: body, hasBody: true}
	r.response = resp
	var owners []string
	for _, o := range h.netPages() {
		owners = append(owners, o.id)
	}
	deliverTo(h, owners, Event{Name: "request", Request: r})
	deliverTo(h, owners, Event{Name: "response", Response: resp})
	deliverTo(h, owners, Event{Name: "requestfinished", Request: r})
}

func deliverTo(h *hub, owners []string, e Event) {
	for _, id := range owners {
		if p := h.page(id); p != nil {
			p.events.deliver(e)
		}
	}
	h.state.deliver(e)
}

// pageEvent handles a page event the shims recorded.
func pageEvent(p *Page, e map[string]any) {
	if hookEvent(p, e) {
		return
	}
	s := p.events
	str := func(k, def string) string {
		if v, ok := e[k].(string); ok {
			return v
		}
		return def
	}
	switch str("t", "") {
	case "console":
		m := &ConsoleMessage{kind: str("type", "log"), text: str("text", "")}
		if args, ok := e["args"].([]any); ok {
			for _, a := range args {
				am, _ := a.(map[string]any)
				m.args = append(m.args, am["v"])
			}
		}
		if id, ok := e["worker"].(float64); ok {
			m.worker = p.worker(uint64(id))
		}
		s.mu.Lock()
		s.console = append(s.console, m)
		if len(s.console) > consoleCap {
			s.console = s.console[1:]
		}
		s.mu.Unlock()
		s.deliver(Event{Name: "console", Console: m})
	case "pageerror":
		pe := &PageError{Name: str("name", "Error"), Message: str("message", ""), Stack: str("stack", "")}
		s.mu.Lock()
		s.errors = append(s.errors, pe)
		if len(s.errors) > consoleCap {
			s.errors = s.errors[1:]
		}
		s.mu.Unlock()
		s.deliver(Event{Name: "pageerror", PageError: pe})
	case "nav":
		url := str("url", "")
		p.noteLocation(url)
		s.deliver(Event{Name: "framenavigated", URL: url})
	case "domcontentloaded":
		s.deliver(Event{Name: "domcontentloaded"})
	case "load":
		s.deliver(Event{Name: "load"})
	case "call":
		name := str("name", "")
		id := e["id"]
		args, _ := e["args"].([]any)
		binding := s.binding(name)
		if binding == nil {
			binding = p.context.hub.state.binding(name)
		}
		go func() {
			d := map[string]any{"ok": true}
			if binding != nil {
				v, err := binding(args)
				switch {
				case err != nil:
					d = map[string]any{"ok": false, "e": errorMessage(err)}
				case v != nil:
					d["v"] = v
				}
			}
			script := fmt.Sprintf("window.__ts ? window.__ts.settle(%s, %s) : 'gone'", jsonText(id), jsonText(d))
			_, _ = p.engineCall(script, "")
		}()
	case "request", "response", "requestfailed":
		// In proxy mode the stream reports every request; the shims' copies would double them.
	default:
		s.deliver(Event{Name: "other", Data: e})
	}
}

func errorMessage(err error) string {
	if e, ok := err.(*Error); ok {
		return e.Message
	}
	return err.Error()
}

// routeRequest runs the routes for a held request: the owning pages'
// first, then the context's; with none deciding, it continues. A
// redirect hop skips them. Extra headers go on whichever way it continues.
func routeRequest(ctx *BrowserContext, r *Request, pages []*Page, skipRoutes, extended bool) {
	var carried Overrides
	if extended {
		carried.Headers = r.headers.clone()
	}
	var states []*eventState
	if !skipRoutes {
		for _, p := range pages {
			states = append(states, p.events)
		}
		states = append(states, ctx.hub.state)
	}
	for _, s := range states {
		for _, handler := range s.pickRoutes(r.url) {
			route := newRoute(r, carried)
			err := handler(route)
			switch route.settled() {
			case fellBack:
				route.mu.Lock()
				carried = route.carried
				route.mu.Unlock()
			case decided:
				return
			default:
				// Returned without deciding: the request waits, as in
				// Playwright, unless the handler failed.
				if err != nil {
					_ = route.Abort()
				}
				return
			}
		}
	}
	_ = newRoute(r, carried).Continue()
}

// bindingScript is the page script that defines binding name (calls go
// through the shims' queue).
func bindingScript(name string) string {
	n := jsString(name)
	return "(function(){if(window.top!==window)return;var ts=window.__ts;if(!ts)return;" +
		"window[" + n + "]=function(){var args=[].slice.call(arguments);return new Promise(function(res,rej){" +
		"var id='b'+(++ts.seq);ts.wait[id]=function(d){if(d.ok)res(d.v);else rej(new Error(d.e));};" +
		"var enc;try{enc=JSON.parse(JSON.stringify(args));}catch(e){enc=[];}" +
		"ts.ev.push({t:'call',id:id,name:" + n + ",args:enc});});};})();"
}
