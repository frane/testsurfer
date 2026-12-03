package testsurfer

// Accessibility snapshots, rendered and matched by the daemon (vs_aria).

import (
	"encoding/base64"
	"strconv"
	"strings"
	"time"
)

type ariaResult struct {
	found      bool
	matched    bool
	hasMatched bool
	text       string
}

// aria makes one vs_aria call: the page, or the element scope finds (strict).
func aria(p *Page, scope *Locator, template *string, timeout time.Duration) (*ariaResult, error) {
	pageID, err := p.ensureOpen()
	if err != nil {
		return nil, err
	}
	req := newRequest("vs_aria", pageID).flagValue("session", p.sessionID).
		flagValue("timeout", strconv.FormatInt(timeout.Milliseconds(), 10))
	if scope != nil {
		r, err := scope.request("refs", map[string]any{})
		if err != nil {
			return nil, err
		}
		req.flagValue("locate", jsonText(map[string]any{"steps": r.steps, "op": "refs", "args": map[string]any{}}))
	}
	if template != nil {
		req.flagValue("expect", base64.StdEncoding.EncodeToString([]byte(*template)))
	}
	resp, err := p.wire.call(req)
	if err != nil {
		return nil, err
	}
	field := func(k string) (string, bool) {
		for _, l := range resp.body {
			if rest, ok := strings.CutPrefix(l, k); ok {
				if v, ok := strings.CutPrefix(rest, " "); ok {
					return v, true
				}
			}
		}
		return "", false
	}
	out := &ariaResult{}
	if t, ok := field("text"); ok {
		if b, err := base64.StdEncoding.DecodeString(strings.TrimSpace(t)); err == nil {
			out.text = string(b)
		}
	}
	f, _ := field("found")
	out.found = f == "1"
	if m, ok := field("match"); ok {
		out.hasMatched, out.matched = true, m == "1"
	}
	return out, nil
}

// AriaSnapshot is the whole page's accessibility tree as template text
// (see LocatorAssertions.ToMatchAriaSnapshot).
func (p *Page) AriaSnapshot() (string, error) {
	r, err := aria(p, nil, nil, 0)
	if err != nil {
		return "", err
	}
	return r.text, nil
}

// AriaSnapshot is the element's accessibility subtree as template text,
// ready to paste into ToMatchAriaSnapshot and trim.
func (l *Locator) AriaSnapshot() (string, error) {
	r, err := aria(l.page, l, nil, 0)
	if err != nil {
		return "", err
	}
	if !r.found {
		return "", newError(KindTimeout, "locator.ariaSnapshot: %s not found", l)
	}
	return r.text, nil
}

// ToMatchAriaSnapshot asserts the element's accessibility subtree
// matches template (one `- role "name"` line per node, children
// indented under a colon; see vibesurfer's docs/PRIMITIVES.md 19g).
func (a *LocatorAssertions) ToMatchAriaSnapshot(template string) error {
	budget := a.budget()
	wait := budget
	if a.negated {
		wait = 0
	}
	r, err := aria(a.locator.page, a.locator, &template, wait)
	if err != nil {
		return err
	}
	pass := r.hasMatched && r.matched
	if pass != a.negated {
		return nil
	}
	not := ""
	if a.negated {
		not = "not."
	}
	received := "<element(s) not found>"
	if r.found {
		received = "\n" + r.text
	}
	return newError(KindAssertion, "expect(locator).%stoMatchAriaSnapshot(expected) failed\n\nLocator: %s\nExpected: \n%s\nReceived: %s\nTimeout: %dms\n",
		not, a.locator, strings.TrimSpace(template), received, budget.Milliseconds())
}
