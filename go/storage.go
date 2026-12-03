package testsurfer

// Storage: a context's storage state (cookies and each origin's
// localStorage), persistent contexts kept in a directory, and a page's
// localStorage and sessionStorage.

import (
	"encoding/json"
	"os"
	"path/filepath"
)

// NameValue is one name and value of a Web Storage area.
type NameValue struct {
	Name  string `json:"name"`
	Value string `json:"value"`
}

// OriginState is an origin's localStorage.
type OriginState struct {
	Origin       string      `json:"origin"`
	LocalStorage []NameValue `json:"localStorage"`
}

// StorageState holds cookies and localStorage, as Playwright saves them (storageState).
type StorageState struct {
	Cookies []Cookie      `json:"cookies"`
	Origins []OriginState `json:"origins"`
}

// LoadStorageState reads a state saved with StorageState(path).
func LoadStorageState(path string) (*StorageState, error) {
	text, err := os.ReadFile(path)
	if err != nil {
		return nil, newError(KindUsage, "storageState %s: %v", path, err)
	}
	var s StorageState
	if err := json.Unmarshal(text, &s); err != nil {
		return nil, newError(KindUsage, "storageState %s: %v", path, err)
	}
	return &s, nil
}

func (s *StorageState) save(path string) error {
	if err := os.MkdirAll(filepath.Dir(path), 0o755); err != nil {
		return newError(KindUsage, "storageState: %v", err)
	}
	if s.Cookies == nil {
		s.Cookies = []Cookie{}
	}
	if s.Origins == nil {
		s.Origins = []OriginState{}
	}
	text, err := json.MarshalIndent(s, "", "  ")
	if err != nil {
		return newError(KindUsage, "storageState: %v", err)
	}
	if err := os.WriteFile(path, text, 0o644); err != nil {
		return newError(KindUsage, "storageState %s: %v", path, err)
	}
	return nil
}

const readOrigin = `() => {
  const o = location.origin;
  if (!o || o === 'null') return null;
  const items = [];
  for (let i = 0; i < localStorage.length; i++) {
    const k = localStorage.key(i);
    if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });
  }
  return { origin: o, localStorage: items };
}`

// StorageState is the context's cookies and the localStorage of its
// pages' origins; with path, it is also written there as JSON.
func (c *BrowserContext) StorageState(path ...string) (*StorageState, error) {
	cookies, err := c.Cookies()
	if err != nil {
		return nil, err
	}
	state := &StorageState{Cookies: cookies}
	for _, p := range c.Pages() {
		if p.openID() == "" {
			continue
		}
		o, err := As[*OriginState](p.Evaluate(readOrigin))
		if err != nil || o == nil || len(o.LocalStorage) == 0 {
			continue
		}
		dup := false
		for _, x := range state.Origins {
			dup = dup || x.Origin == o.Origin
		}
		if !dup {
			state.Origins = append(state.Origins, *o)
		}
	}
	if len(path) > 0 && path[0] != "" {
		if err := state.save(path[0]); err != nil {
			return nil, err
		}
	}
	return state, nil
}

// applyStorageState puts state's cookies in the jar and its localStorage in each origin.
func (c *BrowserContext) applyStorageState(state *StorageState) error {
	if len(state.Cookies) > 0 {
		list := make([]NewCookie, len(state.Cookies))
		for i, ck := range state.Cookies {
			list[i] = newCookieFrom(ck)
		}
		if err := c.AddCookies(list...); err != nil {
			return err
		}
	}
	var origins []OriginState
	for _, o := range state.Origins {
		if len(o.LocalStorage) > 0 {
			origins = append(origins, o)
		}
	}
	if len(origins) == 0 {
		return nil
	}
	// A page at each origin, its document made up by a route, sets the items.
	page, err := c.NewPage()
	if err != nil {
		return err
	}
	for _, o := range origins {
		url := o.Origin + "/__testsurfer_storage_state__"
		err := page.Route(url, func(r *Route) error {
			return r.Fulfill(Fulfill{Body: []byte("<!doctype html><title>storage</title>"), ContentType: "text/html"})
		})
		if err != nil {
			return err
		}
		if _, err := page.Goto(url); err != nil {
			return err
		}
		if _, err := page.Evaluate("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", o.LocalStorage); err != nil {
			return err
		}
		if err := page.UnrouteAll(); err != nil {
			return err
		}
	}
	return page.Close()
}

// PersistentContext is a context whose cookies and localStorage live in
// a directory: loaded on launch, written back on Close, so a later
// launch with the same directory starts where this one ended. Session
// cookies end with it.
type PersistentContext struct {
	*BrowserContext
	browser *Browser
	file    string
}

// Close saves the state to the directory, then closes the context and the browser.
func (pc *PersistentContext) Close() error {
	if state, err := pc.BrowserContext.StorageState(); err == nil {
		kept := state.Cookies[:0]
		for _, c := range state.Cookies {
			if c.Expires > 0 {
				kept = append(kept, c)
			}
		}
		state.Cookies = kept
		if err := state.save(pc.file); err != nil {
			return err
		}
	}
	if err := pc.BrowserContext.Close(); err != nil {
		return err
	}
	return pc.browser.Close()
}

// LaunchPersistentContext launches a browser with a context kept in
// userDataDir (see PersistentContext).
func LaunchPersistentContext(userDataDir string, launch LaunchOptions, options ...ContextOptions) (*PersistentContext, error) {
	if err := os.MkdirAll(userDataDir, 0o755); err != nil {
		return nil, newError(KindUsage, "launchPersistentContext %s: %v", userDataDir, err)
	}
	o := firstOr(options)
	file := filepath.Join(userDataDir, "testsurfer-state.json")
	if _, err := os.Stat(file); err == nil {
		s, err := LoadStorageState(file)
		if err != nil {
			return nil, err
		}
		o.StorageState = s
	}
	b, err := Launch(launch)
	if err != nil {
		return nil, err
	}
	ctx, err := b.NewContext(o)
	if err != nil {
		_ = b.Close()
		return nil, err
	}
	return &PersistentContext{BrowserContext: ctx, browser: b, file: file}, nil
}

// WebStorage is a page's localStorage or sessionStorage, for its current origin.
type WebStorage struct {
	page *Page
	area string
}

func (w *WebStorage) call(body string, arg any) (any, error) {
	return w.page.Evaluate("(a) => { const s = window."+w.area+"; "+body+" }", arg)
}

// GetItem is an item's value; ok is false when there is none.
func (w *WebStorage) GetItem(name string) (value string, ok bool, err error) {
	v, err := w.call("return s.getItem(a);", name)
	if err != nil {
		return "", false, err
	}
	s, ok := v.(string)
	return s, ok, nil
}

// SetItem sets an item.
func (w *WebStorage) SetItem(name, value string) error {
	_, err := w.call("s.setItem(a[0], a[1]); return null;", []string{name, value})
	return err
}

// RemoveItem removes an item.
func (w *WebStorage) RemoveItem(name string) error {
	_, err := w.call("s.removeItem(a); return null;", name)
	return err
}

// Clear removes every item.
func (w *WebStorage) Clear() error {
	_, err := w.call("s.clear(); return null;", nil)
	return err
}

// Items are every item, in key order.
func (w *WebStorage) Items() ([]NameValue, error) {
	return As[[]NameValue](w.call("const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;", nil))
}

// LocalStorage is the page's localStorage, for its current origin.
func (p *Page) LocalStorage() *WebStorage { return &WebStorage{page: p, area: "localStorage"} }

// SessionStorage is the page's sessionStorage, for its current origin.
func (p *Page) SessionStorage() *WebStorage { return &WebStorage{page: p, area: "sessionStorage"} }
