package testsurfer

// Cookies of a context, read and written in the engine's jar
// (vs_cookies), HttpOnly ones included.

import (
	"encoding/base64"
	"encoding/json"
	"strings"
	"time"
)

// Cookie is a cookie, as Playwright reports one (and saves it in a storage state).
type Cookie struct {
	Name   string `json:"name"`
	Value  string `json:"value"`
	Domain string `json:"domain"`
	Path   string `json:"path"`
	// Expires is Unix seconds; -1 for a session cookie.
	Expires  int64 `json:"expires"`
	HTTPOnly bool  `json:"httpOnly"`
	Secure   bool  `json:"secure"`
	// SameSite is Strict, Lax or None.
	SameSite string `json:"sameSite"`
}

// NewCookie is a cookie to add: with a URL, or a Domain and Path.
type NewCookie struct {
	Name   string
	Value  string
	URL    string
	Domain string
	Path   string
	// Expires is Unix seconds; 0 for a session cookie.
	Expires  int64
	HTTPOnly bool
	// Secure defaults to whether URL is https.
	Secure   *bool
	SameSite string
}

// CookieFor is a cookie for url.
func CookieFor(name, value, url string) NewCookie {
	return NewCookie{Name: name, Value: value, URL: url}
}

func newCookieFrom(c Cookie) NewCookie {
	n := NewCookie{Name: c.Name, Value: c.Value, Domain: c.Domain, Path: c.Path, HTTPOnly: c.HTTPOnly, Secure: Bool(c.Secure), SameSite: c.SameSite}
	if c.Expires > 0 {
		n.Expires = c.Expires
	}
	return n
}

// CookieFilter says which cookies ClearCookies removes; empty clears all.
type CookieFilter struct {
	Name   string
	Domain string
	Path   string
}

type wireCookie struct {
	Name        string  `json:"name"`
	Value       string  `json:"value"`
	Domain      string  `json:"domain"`
	Path        string  `json:"path"`
	ExpiresUnix *int64  `json:"expires_unix,omitempty"`
	Secure      bool    `json:"secure"`
	HTTPOnly    bool    `json:"http_only"`
	SameSite    *string `json:"same_site,omitempty"`
}

func (c wireCookie) cookie() Cookie {
	out := Cookie{Name: c.Name, Value: c.Value, Domain: c.Domain, Path: c.Path, Expires: -1, HTTPOnly: c.HTTPOnly, Secure: c.Secure}
	if out.Path == "" {
		out.Path = "/"
	}
	if c.ExpiresUnix != nil {
		out.Expires = *c.ExpiresUnix
	}
	ss := ""
	if c.SameSite != nil {
		ss = strings.ToLower(*c.SameSite)
	}
	switch ss {
	case "strict":
		out.SameSite = "Strict"
	case "lax":
		out.SameSite = "Lax"
	default:
		out.SameSite = "None"
	}
	return out
}

// urlParts are the scheme, lowercase host and path of a URL.
func urlParts(url string) (scheme, host, path string, ok bool) {
	scheme, rest, ok := strings.Cut(url, "://")
	if !ok {
		return "", "", "", false
	}
	end := strings.IndexAny(rest, "/?#")
	if end < 0 {
		end = len(rest)
	}
	authority := rest[:end]
	if i := strings.LastIndex(authority, "@"); i >= 0 {
		authority = authority[i+1:]
	}
	if strings.HasPrefix(authority, "[") {
		if i := strings.Index(authority, "]"); i >= 0 {
			authority = authority[:i+1]
		}
	} else if i := strings.Index(authority, ":"); i >= 0 {
		authority = authority[:i]
	}
	pathEnd := len(rest)
	if i := strings.IndexAny(rest[end:], "?#"); i >= 0 {
		pathEnd = end + i
	}
	path = "/"
	if end != pathEnd {
		path = rest[end:pathEnd]
	}
	return strings.ToLower(scheme), strings.ToLower(authority), path, true
}

func toWire(c NewCookie) (wireCookie, error) {
	scheme, host, path, ok := "", "", "", false
	if c.URL != "" {
		scheme, host, path, ok = urlParts(c.URL)
	}
	domain := c.Domain
	if domain == "" {
		if !ok {
			return wireCookie{}, newError(KindUsage, "browserContext.addCookies: a cookie needs url or domain")
		}
		domain = host
	}
	cpath := c.Path
	if cpath == "" {
		cpath = "/"
		if ok {
			cpath = path[:strings.LastIndex(path, "/")+1]
		}
	}
	secure := scheme == "https"
	if c.Secure != nil {
		secure = *c.Secure
	}
	w := wireCookie{Name: c.Name, Value: c.Value, Domain: domain, Path: cpath, Secure: secure, HTTPOnly: c.HTTPOnly}
	if c.Expires > 0 {
		e := c.Expires
		w.ExpiresUnix = &e
	}
	if c.SameSite != "" {
		s := c.SameSite
		w.SameSite = &s
	}
	return w, nil
}

// goesWith reports whether c goes with a request to url (RFC 6265
// domain, path and secure rules).
func goesWith(c Cookie, url string) bool {
	scheme, host, path, ok := urlParts(url)
	if !ok {
		return false
	}
	d := strings.ToLower(c.Domain)
	var domainOK bool
	if bare, dot := strings.CutPrefix(d, "."); dot {
		domainOK = host == bare || strings.HasSuffix(host, d)
	} else {
		domainOK = host == d
	}
	pathOK := path == c.Path || (strings.HasPrefix(path, c.Path) && (strings.HasSuffix(c.Path, "/") || strings.HasPrefix(path[len(c.Path):], "/")))
	loopback := host == "localhost" || host == "127.0.0.1" || host == "[::1]"
	now := time.Now().Unix()
	return domainOK && pathOK && !(c.Secure && scheme != "https" && !loopback) && !(c.Expires > 0 && c.Expires < now)
}

// jarPage is a page whose jar the cookie calls go through.
func (c *BrowserContext) jarPage() (string, error) {
	for _, p := range c.Pages() {
		if id := p.openID(); id != "" {
			return id, nil
		}
	}
	p, err := c.NewPage()
	if err != nil {
		return "", err
	}
	return p.ensureOpen()
}

func (c *BrowserContext) jar(op string, list []wireCookie) ([]Cookie, error) {
	page, err := c.jarPage()
	if err != nil {
		return nil, err
	}
	req := newRequest("vs_cookies", page, op).flagValue("session", c.sessionID)
	if list != nil {
		raw, err := json.Marshal(list)
		if err != nil {
			return nil, newError(KindUsage, "cookies: %v", err)
		}
		req.arg(base64.StdEncoding.EncodeToString(raw))
	}
	resp, err := c.browser.wire.call(req)
	if err != nil {
		return nil, err
	}
	return parseWireCookies(resp.body), nil
}

func parseWireCookies(body []string) []Cookie {
	text := "[]"
	if len(body) > 0 {
		text = body[0]
	}
	var ws []wireCookie
	_ = json.Unmarshal([]byte(text), &ws)
	out := make([]Cookie, len(ws))
	for i, w := range ws {
		out[i] = w.cookie()
	}
	return out
}

// AddCookies adds cookies to the context's jar.
func (c *BrowserContext) AddCookies(cookies ...NewCookie) error {
	list := make([]wireCookie, 0, len(cookies))
	for _, nc := range cookies {
		w, err := toWire(nc)
		if err != nil {
			return err
		}
		list = append(list, w)
	}
	_, err := c.jar("set", list)
	return err
}

// Cookies are the context's cookies, HttpOnly included; with urls, only
// those that go with a request to one of them.
func (c *BrowserContext) Cookies(urls ...string) ([]Cookie, error) {
	all, err := c.jar("list", nil)
	if err != nil || len(urls) == 0 {
		return all, err
	}
	var out []Cookie
	for _, ck := range all {
		for _, u := range urls {
			if goesWith(ck, u) {
				out = append(out, ck)
				break
			}
		}
	}
	return out, nil
}

// ClearCookies removes the cookies filter matches (all, when it is empty).
func (c *BrowserContext) ClearCookies(filter ...CookieFilter) error {
	f := firstOr(filter)
	var keep []Cookie
	if f.Name != "" || f.Domain != "" || f.Path != "" {
		all, err := c.jar("list", nil)
		if err != nil {
			return err
		}
		test := func(want, v string) bool { return want == "" || want == v }
		for _, ck := range all {
			if !(test(f.Name, ck.Name) && test(f.Domain, ck.Domain) && test(f.Path, ck.Path)) {
				keep = append(keep, ck)
			}
		}
	}
	if _, err := c.jar("clear", nil); err != nil {
		return err
	}
	if len(keep) > 0 {
		list := make([]wireCookie, len(keep))
		for i, ck := range keep {
			ss := ck.SameSite
			w := wireCookie{Name: ck.Name, Value: ck.Value, Domain: ck.Domain, Path: ck.Path, Secure: ck.Secure, HTTPOnly: ck.HTTPOnly, SameSite: &ss}
			if ck.Expires > 0 {
				e := ck.Expires
				w.ExpiresUnix = &e
			}
			list[i] = w
		}
		if _, err := c.jar("set", list); err != nil {
			return err
		}
	}
	return nil
}
