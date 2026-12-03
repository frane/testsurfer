package testsurfer

// Context and media emulation: Playwright's context options, done by
// the daemon (vs_emulate). The page side runs at each document's start;
// headers, credentials, offline and script policy are done by the
// session's proxy.

import (
	"encoding/base64"
	"strings"
)

// Geolocation is a position navigator.geolocation reports.
type Geolocation struct {
	Latitude  float64
	Longitude float64
	Accuracy  float64
}

func (g Geolocation) json() map[string]any {
	return map[string]any{"latitude": g.Latitude, "longitude": g.Longitude, "accuracy": g.Accuracy}
}

// HTTPCredentials are credentials for HTTP authentication, sent to
// Origin (every origin when empty).
type HTTPCredentials struct {
	Username string
	Password string
	Origin   string
}

func (c HTTPCredentials) json() map[string]any {
	var origin any
	if c.Origin != "" {
		origin = c.Origin
	}
	return map[string]any{"username": c.Username, "password": c.Password, "origin": origin}
}

// Media holds media features, as page.emulateMedia takes them. An empty
// field leaves that feature as it is.
type Media struct {
	// Media is screen or print.
	Media string
	// ColorScheme is light, dark or no-preference.
	ColorScheme string
	// ReducedMotion is reduce or no-preference.
	ReducedMotion string
	// ForcedColors is active or none.
	ForcedColors string
	// Contrast is more or no-preference.
	Contrast string
}

func (m Media) fields(out map[string]any) {
	for _, kv := range [][2]string{{"media", m.Media}, {"colorScheme", m.ColorScheme}, {"reducedMotion", m.ReducedMotion},
		{"forcedColors", m.ForcedColors}, {"contrast", m.Contrast}} {
		if kv[1] != "" {
			out[kv[0]] = kv[1]
		}
	}
}

// initialEmulation is the vs_emulate options a new context starts with.
func initialEmulation(o ContextOptions) map[string]any {
	m := map[string]any{}
	if o.UserAgent != "" {
		m["userAgent"] = o.UserAgent
	}
	if o.Locale != "" {
		m["locale"] = o.Locale
	}
	if o.TimezoneID != "" {
		m["timezoneId"] = o.TimezoneID
	}
	if o.HasTouch || o.IsMobile {
		m["hasTouch"] = true
	}
	if o.IsMobile {
		m["isMobile"] = true
	}
	if o.JavaScriptEnabled != nil && !*o.JavaScriptEnabled {
		m["javaScriptEnabled"] = false
	}
	if o.BypassCSP {
		m["bypassCSP"] = true
	}
	if o.Geolocation != nil {
		m["geolocation"] = o.Geolocation.json()
	}
	if len(o.Permissions) > 0 {
		m["permissions"] = o.Permissions
	}
	if o.Offline {
		m["offline"] = true
	}
	if len(o.ExtraHTTPHeaders) > 0 {
		m["extraHTTPHeaders"] = lowerHeaders(o.ExtraHTTPHeaders)
	}
	if o.HTTPCredentials != nil {
		m["httpCredentials"] = o.HTTPCredentials.json()
	}
	o.Media.fields(m)
	return m
}

func lowerHeaders(h map[string]string) map[string]any {
	out := make(map[string]any, len(h))
	for k, v := range h {
		out[strings.ToLower(k)] = v
	}
	return out
}

func (c *BrowserContext) emulate(cfg map[string]any) error {
	if len(cfg) == 0 {
		return nil
	}
	req := newRequest("vs_emulate", base64.StdEncoding.EncodeToString([]byte(jsonText(cfg)))).flagValue("session", c.sessionID)
	_, err := c.browser.wire.call(req)
	return err
}

// SetOffline fails every request, and reports navigator.onLine false, while offline.
func (c *BrowserContext) SetOffline(offline bool) error {
	return c.emulate(map[string]any{"offline": offline})
}

// SetGeolocation sets the position navigator.geolocation reports; nil makes it unavailable.
func (c *BrowserContext) SetGeolocation(g *Geolocation) error {
	var v any
	if g != nil {
		v = g.json()
	}
	return c.emulate(map[string]any{"geolocation": v})
}

// GrantPermissions grants permissions (geolocation, notifications, ...),
// as navigator.permissions reports them.
func (c *BrowserContext) GrantPermissions(permissions ...string) error {
	c.mu.Lock()
	for _, p := range permissions {
		if !contains(c.granted, p) {
			c.granted = append(c.granted, p)
		}
	}
	all := append([]string{}, c.granted...)
	c.mu.Unlock()
	return c.emulate(map[string]any{"permissions": all})
}

// ClearPermissions revokes every granted permission.
func (c *BrowserContext) ClearPermissions() error {
	c.mu.Lock()
	c.granted = nil
	c.mu.Unlock()
	return c.emulate(map[string]any{"permissions": []string{}})
}

// SetExtraHTTPHeaders sets headers every request of the context carries.
func (c *BrowserContext) SetExtraHTTPHeaders(headers map[string]string) error {
	return c.emulate(map[string]any{"extraHTTPHeaders": lowerHeaders(headers)})
}

// SetHTTPCredentials sets credentials for HTTP authentication; nil stops sending them.
func (c *BrowserContext) SetHTTPCredentials(creds *HTTPCredentials) error {
	var v any
	if creds != nil {
		v = creds.json()
	}
	return c.emulate(map[string]any{"httpCredentials": v})
}

// EmulateMedia emulates media features for this page (page.emulateMedia).
func (p *Page) EmulateMedia(media Media) error {
	cfg := map[string]any{}
	media.fields(cfg)
	if len(cfg) == 0 {
		return nil
	}
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_emulate", base64.StdEncoding.EncodeToString([]byte(jsonText(cfg)))).
		flagValue("session", p.sessionID).flagValue("page", id)
	_, err = p.wire.call(req)
	return err
}
