package testsurfer

// WebSockets, workers and file choosers, from what the page shims
// report on the session stream (vibesurfer's engine/shims): ws* rows
// for sockets (and routed sockets the client answers), worker /
// workerClose, and filechooser. Calls back into the page go through
// window.__ts.

import (
	"encoding/base64"
	"strings"
	"sync"
	"sync/atomic"
	"time"
	"unicode"
)

// WsPayload is a WebSocket message: text, or binary when Binary is set.
type WsPayload struct {
	Text     string
	Binary   []byte
	IsBinary bool
}

func wsPayloadFromWire(d any) WsPayload {
	m, _ := d.(map[string]any)
	if b, ok := m["b"].(string); ok {
		data, _ := base64.StdEncoding.DecodeString(b)
		return WsPayload{Binary: data, IsBinary: true}
	}
	s, _ := m["s"].(string)
	return WsPayload{Text: s}
}

func (p WsPayload) wire() map[string]any {
	if p.IsBinary {
		return map[string]any{"b": base64.StdEncoding.EncodeToString(p.Binary)}
	}
	return map[string]any{"s": p.Text}
}

// String is the text of a text message (a binary one as UTF-8).
func (p WsPayload) String() string {
	if p.IsBinary {
		return string(p.Binary)
	}
	return p.Text
}

// WsEventKind says what happened on a WebSocket.
type WsEventKind int

const (
	WsFrameSent WsEventKind = iota
	WsFrameReceived
	WsClose
	WsError
)

// WsEvent is one thing that happened on a WebSocket; Payload is set for frames.
type WsEvent struct {
	Kind    WsEventKind
	Payload WsPayload
}

// WebSocket is a WebSocket the page opened (Playwright's page.on('websocket')).
type WebSocket struct {
	url     string
	mu      sync.Mutex
	history []WsEvent
	changed chan struct{}
	closed  atomic.Bool
}

func newWebSocket(url string) *WebSocket {
	return &WebSocket{url: url, changed: make(chan struct{})}
}

func (w *WebSocket) push(e WsEvent) {
	if e.Kind == WsClose && w.closed.Swap(true) {
		return
	}
	w.mu.Lock()
	w.history = append(w.history, e)
	close(w.changed)
	w.changed = make(chan struct{})
	w.mu.Unlock()
}

func (w *WebSocket) URL() string    { return w.url }
func (w *WebSocket) IsClosed() bool { return w.closed.Load() }

// WaitForEvent returns the first event test accepts, from the socket's
// start (events nobody waited for are kept, so none is missed). It
// fails after timeout.
func (w *WebSocket) WaitForEvent(test func(WsEvent) bool, timeout time.Duration) (WsEvent, error) {
	deadline := time.Now().Add(timeout)
	for {
		w.mu.Lock()
		changed := w.changed
		for _, e := range w.history {
			if test(e) {
				w.mu.Unlock()
				return e, nil
			}
		}
		w.mu.Unlock()
		select {
		case <-changed:
		case <-time.After(time.Until(deadline)):
			return WsEvent{}, newError(KindTimeout, "webSocket.waitForEvent: Timeout %dms exceeded", timeout.Milliseconds())
		}
	}
}

// WaitForFrameSent is the first frame the page sent.
func (w *WebSocket) WaitForFrameSent() (WsPayload, error) {
	e, err := w.WaitForEvent(func(e WsEvent) bool { return e.Kind == WsFrameSent }, 30*time.Second)
	return e.Payload, err
}

// WaitForFrameReceived is the first frame the page received.
func (w *WebSocket) WaitForFrameReceived() (WsPayload, error) {
	e, err := w.WaitForEvent(func(e WsEvent) bool { return e.Kind == WsFrameReceived }, 30*time.Second)
	return e.Payload, err
}

// WebSocketRoute is a socket the page opened that a RouteWebSocket
// handler answers. The page side talks to the page; ConnectToServer
// gives the side that talks to the real server.
type WebSocketRoute struct {
	page       *Page
	id         uint64
	url        string
	serverSide bool

	mu        sync.Mutex
	onMessage func(WsPayload) error
	onClose   func(code int, reason string) error
	server    *WebSocketRoute
}

func newWebSocketRoute(p *Page, id uint64, url string, serverSide bool) *WebSocketRoute {
	return &WebSocketRoute{page: p, id: id, url: url, serverSide: serverSide}
}

func (r *WebSocketRoute) URL() string { return r.url }

// Send sends text to the page (page side) or to the server (server side).
func (r *WebSocketRoute) Send(text string) error { return r.SendPayload(WsPayload{Text: text}) }

// SendBytes sends a binary message.
func (r *WebSocketRoute) SendBytes(data []byte) error {
	return r.SendPayload(WsPayload{Binary: data, IsBinary: true})
}

// SendPayload sends a message to the page (page side) or to the server (server side).
func (r *WebSocketRoute) SendPayload(m WsPayload) error {
	if !r.serverSide {
		if ws := r.page.socket(r.id); ws != nil {
			ws.push(WsEvent{Kind: WsFrameReceived, Payload: m})
		}
	}
	f := "wsDeliver"
	if r.serverSide {
		f = "wsServerSend"
	}
	return r.page.wsCall(f, []any{r.id, m.wire()})
}

// Close closes the page's socket (page side) or the server's (server side);
// code 0 means 1000.
func (r *WebSocketRoute) Close(code int, reason string) error {
	f := "wsCloseFake"
	if r.serverSide {
		f = "wsServerClose"
	}
	if code == 0 {
		code = 1000
	}
	return r.page.wsCall(f, []any{r.id, code, reason})
}

// OnMessage handles each message instead of passing it on.
func (r *WebSocketRoute) OnMessage(handler func(WsPayload) error) {
	r.mu.Lock()
	r.onMessage = handler
	r.mu.Unlock()
}

// OnClose handles the close instead of passing it on.
func (r *WebSocketRoute) OnClose(handler func(code int, reason string) error) {
	r.mu.Lock()
	r.onClose = handler
	r.mu.Unlock()
}

// ConnectToServer connects to the real server; messages flow through
// unless a handler takes them.
func (r *WebSocketRoute) ConnectToServer() (*WebSocketRoute, error) {
	if r.serverSide {
		return nil, newError(KindUsage, "connectToServer must be called on the page side")
	}
	r.mu.Lock()
	if r.server != nil {
		s := r.server
		r.mu.Unlock()
		return s, nil
	}
	s := newWebSocketRoute(r.page, r.id, r.url, true)
	r.server = s
	r.mu.Unlock()
	go func() { _ = r.page.wsCall("wsConnect", []any{r.id}) }()
	return s, nil
}

func (r *WebSocketRoute) serverRoute() *WebSocketRoute {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.server
}

func (r *WebSocketRoute) messageHandler() func(WsPayload) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.onMessage
}

func (r *WebSocketRoute) closeHandler() func(int, string) error {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.onClose
}

func (r *WebSocketRoute) onPageMessage(m WsPayload) error {
	if h := r.messageHandler(); h != nil {
		return h(m)
	}
	if s := r.serverRoute(); s != nil {
		return s.SendPayload(m)
	}
	return nil
}

func (r *WebSocketRoute) onServerMessage(m WsPayload) error {
	if s := r.serverRoute(); s != nil {
		if h := s.messageHandler(); h != nil {
			return h(m)
		}
	}
	return r.SendPayload(m)
}

func (r *WebSocketRoute) pageClosed(code int, reason string) error {
	if h := r.closeHandler(); h != nil {
		if err := h(code, reason); err != nil {
			return err
		}
	} else if s := r.serverRoute(); s != nil {
		if err := s.Close(code, reason); err != nil {
			return err
		}
	}
	if code == 0 {
		code = 1000
	}
	return r.page.wsCall("wsCloseFake", []any{r.id, code, reason})
}

func (r *WebSocketRoute) serverClosed(code int, reason string) error {
	if s := r.serverRoute(); s != nil {
		if h := s.closeHandler(); h != nil {
			return h(code, reason)
		}
	}
	return r.Close(code, reason)
}

// Worker is a dedicated worker the page started.
type Worker struct {
	page *Page
	id   uint64
	url  string
}

func (w *Worker) URL() string { return w.url }

// Evaluate runs function (or an expression) in the worker and returns its result.
func (w *Worker) Evaluate(function string, arg ...any) (any, error) {
	src := function
	if !isFunction(function) {
		src = "() => (" + function + ")"
	}
	var a any
	if len(arg) > 0 {
		a = arg[0]
	}
	return w.page.Evaluate("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", []any{w.id, src, a})
}

// isFunction reports whether src is a function (function ..., (a) => ...,
// a => ..., any of them async), not an expression.
func isFunction(src string) bool {
	s := strings.TrimLeftFunc(src, unicode.IsSpace)
	if rest, ok := strings.CutPrefix(s, "async"); ok {
		s = strings.TrimLeftFunc(rest, unicode.IsSpace)
	}
	if strings.HasPrefix(s, "(") || strings.HasPrefix(s, "function") {
		return true
	}
	end := strings.IndexFunc(s, func(r rune) bool { return !(unicode.IsLetter(r) || unicode.IsDigit(r) || r == '_' || r == '$') })
	if end < 0 {
		end = len(s)
	}
	return end > 0 && strings.HasPrefix(strings.TrimLeftFunc(s[end:], unicode.IsSpace), "=>")
}

// FileChooser is a file input the page tried to open (Playwright's filechooser).
type FileChooser struct {
	page     *Page
	id       uint64
	multiple bool
}

func (f *FileChooser) Page() *Page      { return f.page }
func (f *FileChooser) IsMultiple() bool { return f.multiple }

// SetFiles puts files in the input, as a user picking them would.
func (f *FileChooser) SetFiles(files ...InputFile) error {
	list := make([]any, 0, len(files))
	for _, file := range files {
		name, mime, data, err := file.read("fileChooser.setFiles")
		if err != nil {
			return err
		}
		if file.Path != "" {
			mime = ""
		}
		list = append(list, map[string]any{"name": name, "type": mime, "b64": base64.StdEncoding.EncodeToString(data)})
	}
	_, err := f.page.Evaluate(`([id, files]) => {
                  const input = window.__ts.fcEls[id];
                  const dt = new DataTransfer();
                  for (const f of files) {
                    const bin = atob(f.b64), u = new Uint8Array(bin.length);
                    for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
                    dt.items.add(new File([u], f.name, { type: f.type }));
                  }
                  input.files = dt.files;
                  input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
                  input.dispatchEvent(new Event('change', { bubbles: true }));
                  return null;
                }`, []any{f.id, list})
	return err
}

type wsRouteEntry struct {
	matcher *urlMatcher
	handler func(*WebSocketRoute) error
}

// hookState holds a page's sockets, socket routes and workers.
type hookState struct {
	mu      sync.Mutex
	sockets map[uint64]*WebSocket
	routed  map[uint64]*WebSocketRoute
	routes  []wsRouteEntry
	workers map[uint64]*Worker
}

func (p *Page) socket(id uint64) *WebSocket {
	p.hooks.mu.Lock()
	defer p.hooks.mu.Unlock()
	return p.hooks.sockets[id]
}

func (p *Page) routedSocket(id uint64) *WebSocketRoute {
	p.hooks.mu.Lock()
	defer p.hooks.mu.Unlock()
	return p.hooks.routed[id]
}

func (p *Page) wsCall(f string, args []any) error {
	script := "(a) => { if (window.__ts && window.__ts." + f + ") window.__ts." + f + "(...a); return null; }"
	_, err := p.Evaluate(script, args)
	return err
}

// Workers are the page's running workers.
func (p *Page) Workers() []*Worker {
	p.hooks.mu.Lock()
	defer p.hooks.mu.Unlock()
	out := make([]*Worker, 0, len(p.hooks.workers))
	for _, w := range p.hooks.workers {
		out = append(out, w)
	}
	return out
}

func (p *Page) worker(id uint64) *Worker {
	p.hooks.mu.Lock()
	defer p.hooks.mu.Unlock()
	return p.hooks.workers[id]
}

// RouteWebSocket answers the page's WebSockets whose URL matches url
// with handler instead of the server (later routes go first).
func (p *Page) RouteWebSocket(url any, handler func(*WebSocketRoute) error) error {
	m, err := newURLMatcher(url, func(s string) string { return strings.Replace(p.resolveURL(s), "http", "ws", 1) })
	if err != nil {
		return err
	}
	p.hooks.mu.Lock()
	p.hooks.routes = append([]wsRouteEntry{{m, handler}}, p.hooks.routes...)
	p.hooks.mu.Unlock()
	on := "window.__ts && (window.__ts.wsRouting = true);"
	if err := p.AddInitScript(on); err != nil {
		return err
	}
	if p.openID() != "" {
		if _, err := p.Evaluate("() => { " + on + " return null; }"); err != nil {
			return err
		}
	}
	return nil
}

// WaitForWebSocket waits for the next WebSocket the page opens. Call it
// before the action that opens it, then Wait.
func (p *Page) WaitForWebSocket() *Waiter[*WebSocket] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "websocket" }), func(e Event) *WebSocket { return e.WebSocket })
}

// WaitForWorker waits for the next worker the page starts.
func (p *Page) WaitForWorker() *Waiter[*Worker] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "worker" }), func(e Event) *Worker { return e.Worker })
}

// WaitForFileChooser waits for the next file chooser.
func (p *Page) WaitForFileChooser() *Waiter[*FileChooser] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "filechooser" }), func(e Event) *FileChooser { return e.FileChooser })
}

func num(e map[string]any, k string) (uint64, bool) {
	f, ok := e[k].(float64)
	return uint64(f), ok
}

// hookEvent handles a shim row for sockets, workers or file choosers.
// It returns false for other rows.
func hookEvent(p *Page, e map[string]any) bool {
	t, _ := e["t"].(string)
	id, _ := num(e, "id")
	if strings.HasPrefix(t, "ws") {
		return socketEvent(p, t, id, e)
	}
	url, _ := e["url"].(string)
	switch t {
	case "worker":
		w := &Worker{page: p, id: id, url: url}
		p.hooks.mu.Lock()
		if p.hooks.workers == nil {
			p.hooks.workers = map[uint64]*Worker{}
		}
		p.hooks.workers[id] = w
		p.hooks.mu.Unlock()
		p.events.deliver(Event{Name: "worker", Worker: w})
	case "workerClose":
		p.hooks.mu.Lock()
		delete(p.hooks.workers, id)
		p.hooks.mu.Unlock()
	case "filechooser":
		multiple, _ := e["multiple"].(bool)
		p.events.deliver(Event{Name: "filechooser", FileChooser: &FileChooser{page: p, id: id, multiple: multiple}})
	default:
		return false
	}
	return true
}

// socketEvent handles a WebSocket shim row (type t, socket id). It
// returns false for an unknown type.
func socketEvent(p *Page, t string, id uint64, e map[string]any) bool {
	d := func() WsPayload { return wsPayloadFromWire(e["d"]) }
	c, _ := num(e, "code")
	code := int(c)
	reason, _ := e["reason"].(string)
	switch t {
	case "ws":
		url, _ := e["url"].(string)
		ws := newWebSocket(url)
		p.hooks.mu.Lock()
		if p.hooks.sockets == nil {
			p.hooks.sockets = map[uint64]*WebSocket{}
		}
		p.hooks.sockets[id] = ws
		p.hooks.mu.Unlock()
		p.events.deliver(Event{Name: "websocket", WebSocket: ws})
	case "wsSent":
		if ws := p.socket(id); ws != nil {
			ws.push(WsEvent{Kind: WsFrameSent, Payload: d()})
		}
	case "wsRecv":
		if ws := p.socket(id); ws != nil {
			ws.push(WsEvent{Kind: WsFrameReceived, Payload: d()})
		}
	case "wsClose", "wsError":
		if ws := p.socket(id); ws != nil {
			if t == "wsError" {
				ws.push(WsEvent{Kind: WsError})
			}
			ws.push(WsEvent{Kind: WsClose})
		}
	case "wsRouted":
		url, _ := e["url"].(string)
		routedSocket(p, id, url)
	case "wsPageSend":
		if ws := p.socket(id); ws != nil {
			ws.push(WsEvent{Kind: WsFrameSent, Payload: d()})
		}
		if r := p.routedSocket(id); r != nil {
			m := d()
			go func() { _ = r.onPageMessage(m) }()
		}
	case "wsPageClose":
		if r := p.routedSocket(id); r != nil {
			go func() { _ = r.pageClosed(code, reason) }()
		}
		if ws := p.socket(id); ws != nil {
			ws.push(WsEvent{Kind: WsClose})
		}
	case "wsServerMsg":
		if r := p.routedSocket(id); r != nil {
			m := d()
			go func() { _ = r.onServerMessage(m) }()
		}
	case "wsServerClose":
		if r := p.routedSocket(id); r != nil {
			go func() { _ = r.serverClosed(code, reason) }()
		}
	case "wsServerOpen", "wsServerError":
	default:
		return false
	}
	return true
}

// routedSocket keeps and delivers a socket the page opened while
// routing is on, then hands it to the first route matching url, or
// connects it to the server.
func routedSocket(p *Page, id uint64, url string) {
	route := newWebSocketRoute(p, id, url, false)
	ws := newWebSocket(url)
	p.hooks.mu.Lock()
	if p.hooks.sockets == nil {
		p.hooks.sockets = map[uint64]*WebSocket{}
	}
	if p.hooks.routed == nil {
		p.hooks.routed = map[uint64]*WebSocketRoute{}
	}
	p.hooks.sockets[id] = ws
	p.hooks.routed[id] = route
	var handler func(*WebSocketRoute) error
	for _, r := range p.hooks.routes {
		if r.matcher.matches(url) {
			handler = r.handler
			break
		}
	}
	p.hooks.mu.Unlock()
	p.events.deliver(Event{Name: "websocket", WebSocket: ws})
	go func() {
		_ = p.wsCall("wsOpen", []any{id})
		if handler != nil {
			_ = handler(route)
		} else {
			_, _ = route.ConnectToServer()
		}
	}()
}
