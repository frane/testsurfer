package testsurfer

// Network: the requests and responses a context's pages make, and
// routes that answer them. Every request passes vibesurfer's proxy (an
// intercepting session); while a route is set, the proxy holds each
// request until a handler (or, with none matching, testsurfer) decides.

import (
	"encoding/base64"
	"encoding/json"
	"regexp"
	"sort"
	"strconv"
	"strings"
	"sync"
)

func b64(data []byte) string { return base64.StdEncoding.EncodeToString(data) }

func unb64(s string) []byte {
	d, err := base64.StdEncoding.DecodeString(strings.TrimSpace(s))
	if err != nil {
		return nil
	}
	return d
}

// Headers are HTTP headers by lowercase name (repeated names joined by ", ").
type Headers map[string]string

func sortedKeys[V any](m map[string]V) []string {
	keys := make([]string, 0, len(m))
	for k := range m {
		keys = append(keys, k)
	}
	sort.Strings(keys)
	return keys
}

func (h Headers) clone() Headers {
	out := make(Headers, len(h))
	for k, v := range h {
		out[k] = v
	}
	return out
}

// Request is a request a page made (any kind: documents, scripts, images, fetch, XHR).
type Request struct {
	id           uint64
	url          string
	method       string
	headers      Headers
	postData     []byte
	resourceType string
	navigation   bool
	mainFrame    bool
	wire         *wire
	sessionID    string

	mu             sync.Mutex
	response       *Response
	failure        string
	redirectedFrom *Request
	redirectedTo   *Request
}

func (r *Request) String() string { return "Request(" + r.method + " " + r.url + ")" }

func (r *Request) URL() string      { return r.url }
func (r *Request) Method() string   { return r.method }
func (r *Request) Headers() Headers { return r.headers }

// Header is a header's value, by any case of its name.
func (r *Request) Header(name string) (string, bool) {
	v, ok := r.headers[strings.ToLower(name)]
	return v, ok
}

// PostData is the request body, as text.
func (r *Request) PostData() string { return string(r.postData) }

// PostDataBuffer is the request body; nil when there is none.
func (r *Request) PostDataBuffer() []byte { return r.postData }

// ResourceType is document, script, stylesheet, image, font, media, fetch, websocket, manifest or other.
func (r *Request) ResourceType() string { return r.resourceType }

// IsNavigationRequest reports whether the request loads a document.
func (r *Request) IsNavigationRequest() bool { return r.navigation }

// Response is the response, once it arrived; nil before.
func (r *Request) Response() *Response {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.response
}

// Failure is why the request failed (net::ERR_... or the route's abort reason); "" when it did not.
func (r *Request) Failure() string {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.failure
}

// RedirectedFrom is the request whose redirect led to this one.
func (r *Request) RedirectedFrom() *Request {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.redirectedFrom
}

// RedirectedTo is the request this one redirected to.
func (r *Request) RedirectedTo() *Request {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.redirectedTo
}

// Response is a response to a request.
type Response struct {
	id                uint64
	url               string
	status            int
	statusText        string
	headers           Headers
	fromServiceWorker bool
	request           *Request
	// body is set for a response already in hand (Route.Fetch).
	body    []byte
	hasBody bool
}

func (r *Response) String() string { return "Response(" + strconv.Itoa(r.status) + " " + r.url + ")" }

func (r *Response) URL() string        { return r.url }
func (r *Response) Status() int        { return r.status }
func (r *Response) StatusText() string { return r.statusText }

// Ok reports a status in the 2xx range.
func (r *Response) Ok() bool         { return r.status >= 200 && r.status < 300 }
func (r *Response) Headers() Headers { return r.headers }

// Header is a header's value, by any case of its name.
func (r *Response) Header(name string) (string, bool) {
	v, ok := r.headers[strings.ToLower(name)]
	return v, ok
}

// FromServiceWorker reports whether a service worker built or took the response.
func (r *Response) FromServiceWorker() bool { return r.fromServiceWorker }
func (r *Response) Request() *Request       { return r.request }

// Body is the body, as the proxy delivered it.
func (r *Response) Body() ([]byte, error) {
	if r.hasBody {
		return r.body, nil
	}
	req := r.request
	resp, err := req.wire.call(newRequest("vs_net_body", strconv.FormatUint(r.id, 10)).flagValue("session", req.sessionID))
	if err != nil {
		return nil, err
	}
	for _, l := range resp.body {
		if b, ok := strings.CutPrefix(l, "body "); ok {
			return unb64(b), nil
		}
	}
	return unb64(""), nil
}

// Text is the body as text.
func (r *Response) Text() (string, error) {
	b, err := r.Body()
	return string(b), err
}

// JSON is the body read as JSON into plain values.
func (r *Response) JSON() (any, error) {
	b, err := r.Body()
	if err != nil {
		return nil, err
	}
	var v any
	if err := json.Unmarshal(b, &v); err != nil {
		return nil, newError(KindUsage, "response.json: %v", err)
	}
	return v, nil
}

// Overrides are changes Continue, Fallback or Fetch make to a request.
type Overrides struct {
	URL      string
	Method   string
	Headers  Headers
	PostData []byte
}

func (o Overrides) merged(base Overrides) Overrides {
	if o.URL == "" {
		o.URL = base.URL
	}
	if o.Method == "" {
		o.Method = base.Method
	}
	if o.Headers == nil {
		o.Headers = base.Headers
	}
	if o.PostData == nil {
		o.PostData = base.PostData
	}
	return o
}

// Fulfill is a response a route answers with.
type Fulfill struct {
	// Status defaults to 200.
	Status      int
	Headers     Headers
	ContentType string
	Body        []byte
}

// FulfillJSON is a 200 with value as JSON.
func FulfillJSON(value any) Fulfill {
	return Fulfill{Body: []byte(jsonText(value)), ContentType: "application/json"}
}

// FulfillFrom is response as it came (from Route.Fetch), to pass on or change.
func FulfillFrom(response *Response) Fulfill {
	h := response.headers.clone()
	// The body may change; the daemon sets its length.
	for _, k := range []string{"content-length", "content-encoding", "transfer-encoding"} {
		delete(h, k)
	}
	return Fulfill{Status: response.status, Headers: h, Body: response.body}
}

// WithJSON replaces the body with value as JSON.
func (f Fulfill) WithJSON(value any) Fulfill {
	f.Body = []byte(jsonText(value))
	f.ContentType = "application/json"
	return f
}

func headerLines(h Headers) string {
	lines := make([]string, 0, len(h))
	for _, k := range sortedKeys(h) {
		lines = append(lines, k+": "+h[k])
	}
	return strings.Join(lines, "\n")
}

type settledState int

const (
	pending settledState = iota
	decided
	// fellBack: the handler fell back; the next handler, or the network, decides.
	fellBack
)

// Route is a held request a route handler decides: fulfill, continue, abort, or fall back.
type Route struct {
	request *Request

	mu      sync.Mutex
	state   settledState
	carried Overrides
}

func newRoute(r *Request, carried Overrides) *Route {
	return &Route{request: r, carried: carried}
}

// Request is the held request.
func (r *Route) Request() *Request { return r.request }

func (r *Route) take() error {
	r.mu.Lock()
	defer r.mu.Unlock()
	if r.state != pending {
		return newError(KindUsage, "Route is already handled!")
	}
	r.state = decided
	return nil
}

func (r *Route) settled() settledState {
	r.mu.Lock()
	defer r.mu.Unlock()
	return r.state
}

func (r *Route) call(primitive string) *request {
	return newRequest(primitive, strconv.FormatUint(r.request.id, 10)).flagValue("session", r.request.sessionID)
}

func withOverrides(req *request, o Overrides) *request {
	if o.URL != "" {
		req.flagValue("url", o.URL)
	}
	if o.Method != "" {
		req.flagValue("method", o.Method)
	}
	if o.Headers != nil {
		req.flagValue("headers", headerLines(o.Headers))
	}
	if o.PostData != nil {
		req.flagValue("body-b64", b64(o.PostData))
	}
	return req
}

func (r *Route) merged(o Overrides) Overrides {
	r.mu.Lock()
	base := r.carried
	r.mu.Unlock()
	return o.merged(base)
}

// Fulfill answers with response; the request never reaches the network.
func (r *Route) Fulfill(response Fulfill) error {
	if err := r.take(); err != nil {
		return err
	}
	h := response.Headers.clone()
	if response.ContentType != "" {
		h["content-type"] = response.ContentType
	}
	status := response.Status
	if status == 0 {
		status = 200
	}
	req := r.call("vs_net_fulfill").flagValue("status", strconv.Itoa(status))
	if len(h) > 0 {
		req.flagValue("headers", headerLines(h))
	}
	if len(response.Body) > 0 {
		req.flagValue("body-b64", b64(response.Body))
	}
	_, err := r.request.wire.call(req)
	return err
}

// Continue sends the request on, with overrides applied.
func (r *Route) Continue(overrides ...Overrides) error {
	if err := r.take(); err != nil {
		return err
	}
	o := r.merged(firstOr(overrides))
	_, err := r.request.wire.call(withOverrides(r.call("vs_net_continue"), o))
	return err
}

// Abort fails the request (failed by default, or e.g. connectionrefused).
func (r *Route) Abort(errorCode ...string) error {
	if err := r.take(); err != nil {
		return err
	}
	code := "failed"
	if len(errorCode) > 0 && errorCode[0] != "" {
		code = errorCode[0]
	}
	r.request.mu.Lock()
	r.request.failure = code
	r.request.mu.Unlock()
	_, err := r.request.wire.call(r.call("vs_net_abort").flagValue("error", code))
	return err
}

// Fallback lets the next matching handler decide, or the network; overrides carry over.
func (r *Route) Fallback(overrides ...Overrides) error {
	r.mu.Lock()
	if r.state != pending {
		r.mu.Unlock()
		return newError(KindUsage, "Route is already handled!")
	}
	r.state = fellBack
	base := r.carried
	r.carried = firstOr(overrides).merged(base)
	r.mu.Unlock()
	return nil
}

// Fetch performs the request (with overrides) and returns its response,
// without delivering it: the handler then fulfills with it, or changes it.
func (r *Route) Fetch(overrides ...Overrides) (*Response, error) {
	o := r.merged(firstOr(overrides))
	resp, err := r.request.wire.call(withOverrides(r.call("vs_net_fetch"), o))
	if err != nil {
		return nil, err
	}
	parsed := parseResponseBlock(resp.body)
	var body []byte
	for _, l := range resp.body {
		if b, ok := strings.CutPrefix(l, "body "); ok {
			body = unb64(b)
			break
		}
	}
	return &Response{id: r.request.id, url: parsed.url, status: parsed.status, statusText: parsed.statusText,
		headers: parsed.headers, request: r.request, body: body, hasBody: true}, nil
}

// parsedResponse is a response block: res <id> <status> <url> <reason> and h lines.
type parsedResponse struct {
	id         uint64
	status     int
	url        string
	statusText string
	headers    Headers
}

func parseResponseBlock(lines []string) parsedResponse {
	out := parsedResponse{headers: Headers{}}
	for _, line := range lines {
		if rest, ok := strings.CutPrefix(line, "res "); ok {
			parts := strings.SplitN(rest, " ", 4)
			at := func(i int) string {
				if i < len(parts) {
					return parts[i]
				}
				return ""
			}
			out.id, _ = strconv.ParseUint(at(0), 10, 64)
			out.status, _ = strconv.Atoi(at(1))
			out.url = at(2)
			out.statusText = at(3)
		} else if h, ok := strings.CutPrefix(line, "h "); ok {
			addHeader(out.headers, h)
		}
	}
	return out
}

func addHeader(h Headers, line string) {
	k, v, ok := strings.Cut(line, ": ")
	if !ok {
		k, v = line, ""
	}
	k = strings.ToLower(k)
	if prev, ok := h[k]; ok {
		h[k] = prev + ", " + v
	} else {
		h[k] = v
	}
}

type streamKind int

const (
	evReq streamKind = iota
	evRes
	evFin
	evFail
	evPage
	evClose
	evCrash
	evDialog
	evEv
	evSw
	evDownload
)

// streamEvent is one event of the session stream, parsed (vibesurfer PRIMITIVES.md 19b).
type streamEvent struct {
	kind      streamKind
	id        uint64
	method    string
	url       string
	reqType   string
	nav       bool
	mainFrame bool
	headers   Headers
	body      []byte
	status    int
	reason    string
	errText   string
	opener    string
	page      string
	dialog    string
	message   string
	def       string
	events    []any
	info      map[string]any
	filename  string
	size      uint64
	mime      string
	failure   *string
}

func field(parts []string, key string) (string, bool) {
	for _, p := range parts {
		if rest, ok := strings.CutPrefix(p, key); ok {
			if v, ok := strings.CutPrefix(rest, "="); ok {
				return v, true
			}
		}
	}
	return "", false
}

// parseStream splits a vs_net_poll body into events.
func parseStream(lines []string) []*streamEvent {
	var out []*streamEvent
	last := func() *streamEvent {
		if len(out) == 0 {
			return nil
		}
		return out[len(out)-1]
	}
	for _, line := range lines {
		if h, ok := strings.CutPrefix(line, "h "); ok {
			if e := last(); e != nil && (e.kind == evReq || e.kind == evRes) {
				addHeader(e.headers, h)
			}
			continue
		}
		if b, ok := strings.CutPrefix(line, "body "); ok {
			if e := last(); e != nil && e.kind == evReq {
				e.body = unb64(b)
				if e.body == nil {
					e.body = []byte{}
				}
			}
			continue
		}
		parts := strings.Split(line, " ")
		num := func(i int) uint64 {
			if i < len(parts) {
				n, _ := strconv.ParseUint(parts[i], 10, 64)
				return n
			}
			return 0
		}
		text := func(i int) string {
			if i < len(parts) {
				return parts[i]
			}
			return ""
		}
		rest := func(i int) string {
			if i < len(parts) {
				return strings.Join(parts[i:], " ")
			}
			return ""
		}
		var ev *streamEvent
		switch parts[0] {
		case "req":
			kind, ok := field(parts, "type")
			if !ok {
				kind = "other"
			}
			nav, _ := field(parts, "nav")
			frame, _ := field(parts, "frame")
			ev = &streamEvent{kind: evReq, id: num(1), method: text(2), url: text(3), reqType: kind,
				nav: nav == "1", mainFrame: frame != "sub", headers: Headers{}}
		case "res":
			ev = &streamEvent{kind: evRes, id: num(1), status: int(num(2)), url: text(3), reason: rest(4), headers: Headers{}}
		case "fin":
			ev = &streamEvent{kind: evFin, id: num(1)}
		case "fail":
			ev = &streamEvent{kind: evFail, id: num(1), errText: rest(2)}
		case "page":
			ev = &streamEvent{kind: evPage, opener: text(1), page: text(2), url: text(3)}
		case "close":
			ev = &streamEvent{kind: evClose, page: text(1)}
		case "crash":
			ev = &streamEvent{kind: evCrash, page: text(1)}
		case "dialog":
			ev = &streamEvent{kind: evDialog, page: text(1), id: num(2), dialog: text(3),
				message: string(unb64(text(4))), def: string(unb64(text(5)))}
		case "ev":
			var events []any
			_ = json.Unmarshal(unb64(text(2)), &events)
			ev = &streamEvent{kind: evEv, page: text(1), events: events}
		case "sw":
			var info map[string]any
			_ = json.Unmarshal(unb64(text(1)), &info)
			ev = &streamEvent{kind: evSw, info: info}
		case "download":
			s := func(i int) string { return string(unb64(text(i))) }
			ev = &streamEvent{kind: evDownload, page: text(1), id: num(2), filename: s(3), size: num(4), mime: s(5), url: s(6)}
			if e, ok := field(parts, "err"); ok {
				msg := string(unb64(e))
				ev.failure = &msg
			}
		default:
			continue
		}
		out = append(out, ev)
	}
	return out
}

// urlMatcher matches URLs for routes and waits: an exact URL, a ** glob, or a pattern.
type urlMatcher struct {
	exact string
	re    *regexp.Regexp
}

// newURLMatcher reads m (a string or pattern), resolving a relative
// glob or URL with resolve.
func newURLMatcher(m any, resolve func(string) string) (*urlMatcher, error) {
	t, err := toTextMatch(m)
	if err != nil {
		return nil, newError(KindUsage, "bad URL matcher: %v", err)
	}
	if t.regex {
		pattern := t.source
		if strings.Contains(t.flags, "i") {
			pattern = "(?i)" + pattern
		}
		re, err := regexp.Compile(pattern)
		if err != nil {
			return nil, newError(KindUsage, "bad URL pattern /%s/%s: %v", t.source, t.flags, err)
		}
		return &urlMatcher{re: re}, nil
	}
	s := t.text
	pattern := s
	if !strings.HasPrefix(s, "*") && !strings.Contains(s, "://") {
		pattern = resolve(s)
	}
	if strings.ContainsAny(pattern, "*{") {
		re, err := regexp.Compile(globToRegex(pattern))
		if err != nil {
			return nil, newError(KindUsage, "bad URL glob %s: %v", s, err)
		}
		return &urlMatcher{re: re}, nil
	}
	return &urlMatcher{exact: pattern}, nil
}

func (m *urlMatcher) matches(url string) bool {
	if m.re != nil {
		return m.re.MatchString(url)
	}
	return m.exact == url
}
