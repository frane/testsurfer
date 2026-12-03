package testsurfer

// API requests (Playwright's APIRequestContext): HTTP from the daemon
// (vs_request), which follows redirects and keeps cookies.
// Page.Request and BrowserContext.Request share the context's jar with
// its pages, both ways; NewAPIRequestContext has a jar of its own.

import (
	"encoding/base64"
	"encoding/json"
	"fmt"
	"os"
	"strings"
	"sync/atomic"
)

// RequestOptions are what a request carries besides its method and URL.
type RequestOptions struct {
	Headers map[string]string
	// Data is a raw body.
	Data []byte
	// JSON is a body sent as JSON (sets Content-Type: application/json).
	JSON any
	// Form holds fields sent URL-encoded (sets Content-Type).
	Form map[string]string
	// MaxRedirects is how many redirects to follow (nil: 20; 0 returns the first response).
	MaxRedirects *int
}

// APIResponse is a response to an API request, body included.
type APIResponse struct {
	status     int
	statusText string
	url        string
	headers    Headers
	body       []byte
}

func (r *APIResponse) Status() int        { return r.status }
func (r *APIResponse) StatusText() string { return r.statusText }

// Ok reports a 2xx status.
func (r *APIResponse) Ok() bool { return r.status >= 200 && r.status < 300 }

// URL is the URL that answered, after redirects.
func (r *APIResponse) URL() string      { return r.url }
func (r *APIResponse) Headers() Headers { return r.headers }
func (r *APIResponse) Body() []byte     { return r.body }
func (r *APIResponse) Text() string     { return string(r.body) }

// JSON is the body read as JSON into plain values.
func (r *APIResponse) JSON() (any, error) {
	var v any
	if err := json.Unmarshal(r.body, &v); err != nil {
		return nil, newError(KindUsage, "apiResponse.json: %v", err)
	}
	return v, nil
}

// APIRequestContext sends API requests.
type APIRequestContext struct {
	browser *Browser
	// ctx is the context whose jar the requests use; nil for a named jar.
	ctx          *BrowserContext
	jarName      string
	baseURL      string
	extraHeaders map[string]string
	// ownsBrowser: NewAPIRequestContext launched the browser for it.
	ownsBrowser bool
}

// APIContextOptions are the options of NewAPIRequestContext.
type APIContextOptions struct {
	BaseURL          string
	ExtraHTTPHeaders map[string]string
	StorageState     *StorageState
}

var jarSeq atomic.Uint64

func percent(s string) string {
	var b strings.Builder
	for i := 0; i < len(s); i++ {
		c := s[i]
		switch {
		case ('A' <= c && c <= 'Z') || ('a' <= c && c <= 'z') || ('0' <= c && c <= '9') || c == '-' || c == '_' || c == '.' || c == '~':
			b.WriteByte(c)
		case c == ' ':
			b.WriteByte('+')
		default:
			fmt.Fprintf(&b, "%%%02X", c)
		}
	}
	return b.String()
}

type headerPair struct{ k, v string }

// Fetch sends a request; method is GET, POST, ...
func (a *APIRequestContext) Fetch(method, url string, options ...RequestOptions) (*APIResponse, error) {
	o := firstOr(options)
	url = resolveAgainst(a.baseURL, url)
	var headers []headerPair
	for _, k := range sortedKeys(a.extraHeaders) {
		headers = append(headers, headerPair{k, a.extraHeaders[k]})
	}
	body := o.Data
	switch {
	case o.JSON != nil:
		headers = append(headers, headerPair{"content-type", "application/json"})
		body = []byte(jsonText(o.JSON))
	case len(o.Form) > 0:
		headers = append(headers, headerPair{"content-type", "application/x-www-form-urlencoded"})
		var parts []string
		for _, k := range sortedKeys(o.Form) {
			parts = append(parts, percent(k)+"="+percent(o.Form[k]))
		}
		body = []byte(strings.Join(parts, "&"))
	}
	for _, k := range sortedKeys(o.Headers) {
		kept := headers[:0]
		for _, h := range headers {
			if !strings.EqualFold(h.k, k) {
				kept = append(kept, h)
			}
		}
		headers = append(kept, headerPair{k, o.Headers[k]})
	}
	wireHeaders := make([]any, len(headers))
	for i, h := range headers {
		wireHeaders[i] = []string{h.k, h.v}
	}
	spec := map[string]any{"method": strings.ToUpper(method), "url": url, "headers": wireHeaders}
	if body != nil {
		spec["body"] = base64.StdEncoding.EncodeToString(body)
	}
	if o.MaxRedirects != nil {
		spec["maxRedirects"] = *o.MaxRedirects
	}
	req := newRequest("vs_request", "fetch", base64.StdEncoding.EncodeToString([]byte(jsonText(spec))))
	if a.ctx != nil {
		page, err := a.ctx.jarPage()
		if err != nil {
			return nil, err
		}
		req.flagValue("session", a.ctx.sessionID).flagValue("page", page)
	} else {
		req.flagValue("session", a.browser.sessionID).flagValue("jar", a.jarName)
	}
	resp, err := a.browser.wire.call(req)
	if err != nil {
		return nil, err
	}
	block := parseResponseBlock(resp.body)
	var data []byte
	for _, l := range resp.body {
		if b, ok := strings.CutPrefix(l, "body "); ok {
			data = unb64(b)
			break
		}
	}
	return &APIResponse{status: block.status, statusText: block.statusText, url: block.url, headers: block.headers, body: data}, nil
}

func (a *APIRequestContext) Get(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("GET", url, options...)
}

func (a *APIRequestContext) Head(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("HEAD", url, options...)
}

func (a *APIRequestContext) Post(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("POST", url, options...)
}

func (a *APIRequestContext) Put(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("PUT", url, options...)
}

func (a *APIRequestContext) Patch(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("PATCH", url, options...)
}

func (a *APIRequestContext) Delete(url string, options ...RequestOptions) (*APIResponse, error) {
	return a.Fetch("DELETE", url, options...)
}

// StorageState is the jar's cookies (a request context has no storage of its own).
func (a *APIRequestContext) StorageState() (*StorageState, error) {
	if a.ctx != nil {
		cookies, err := a.ctx.Cookies()
		if err != nil {
			return nil, err
		}
		return &StorageState{Cookies: cookies}, nil
	}
	resp, err := a.browser.wire.call(newRequest("vs_request", "jar", a.jarName, "list"))
	if err != nil {
		return nil, err
	}
	return &StorageState{Cookies: parseWireCookies(resp.body)}, nil
}

// Dispose drops the jar (and the browser NewAPIRequestContext launched).
func (a *APIRequestContext) Dispose() error {
	if a.ctx == nil {
		_, _ = a.browser.wire.call(newRequest("vs_request", "jar", a.jarName, "drop"))
	}
	if a.ownsBrowser {
		return a.browser.Close()
	}
	return nil
}

// Request sends API requests that share this context's cookies.
func (c *BrowserContext) Request() *APIRequestContext {
	return &APIRequestContext{browser: c.browser, ctx: c, baseURL: c.browser.options.BaseURL}
}

// Request sends API requests that share the page's context cookies.
func (p *Page) Request() *APIRequestContext { return p.context.Request() }

// NewAPIRequestContext is request.newContext: API requests with a jar of their own.
func NewAPIRequestContext(options ...APIContextOptions) (*APIRequestContext, error) {
	o := firstOr(options)
	b, err := Launch(LaunchOptions{BaseURL: o.BaseURL})
	if err != nil {
		return nil, err
	}
	name := fmt.Sprintf("api-%d-%d", os.Getpid(), jarSeq.Add(1))
	a := &APIRequestContext{browser: b, jarName: name, baseURL: o.BaseURL, extraHeaders: o.ExtraHTTPHeaders, ownsBrowser: true}
	if o.StorageState != nil {
		if err := a.setNamed(o.StorageState.Cookies); err != nil {
			return nil, err
		}
	}
	return a, nil
}

func (a *APIRequestContext) setNamed(cookies []Cookie) error {
	list := make([]map[string]any, len(cookies))
	for i, c := range cookies {
		var exp any
		if c.Expires > 0 {
			exp = c.Expires
		}
		list[i] = map[string]any{"name": c.Name, "value": c.Value, "domain": c.Domain, "path": c.Path,
			"expires_unix": exp, "secure": c.Secure, "http_only": c.HTTPOnly, "same_site": c.SameSite}
	}
	_, err := a.browser.wire.call(newRequest("vs_request", "jar", a.jarName, "set", base64.StdEncoding.EncodeToString([]byte(jsonText(list)))))
	return err
}
