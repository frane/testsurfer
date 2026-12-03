package testsurfer

// History moves and URL waits for a page.

import (
	"strconv"
	"strings"
	"time"
)

// historySettle is how long GoBack and GoForward wait for the URL to
// change before taking the move for a no-op (nothing in history).
const historySettle = 2 * time.Second

const urlPoll = 50 * time.Millisecond

// globToRegex turns a Playwright URL glob into a regular expression
// source: ** any characters, * any but /, {a,b} alternatives.
func globToRegex(glob string) string {
	var out strings.Builder
	out.WriteString("^")
	chars := []rune(glob)
	inGroup := false
	for i := 0; i < len(chars); i++ {
		c := chars[i]
		switch {
		case c == '\\' && i+1 < len(chars):
			// A backslash makes the next character literal.
			i++
			next := chars[i]
			if strings.ContainsRune(`\^$.|?+()[]{}*`, next) {
				out.WriteRune('\\')
			}
			out.WriteRune(next)
		case c == '*' && i+1 < len(chars) && chars[i+1] == '*':
			out.WriteString(".*")
			i++
			// **/ also matches nothing, so **/api matches /api.
			if i+1 < len(chars) && chars[i+1] == '/' {
				out.WriteString("/?")
				i++
			}
		case c == '*':
			out.WriteString("[^/]*")
		case c == '{':
			inGroup = true
			out.WriteRune('(')
		case c == '}' && inGroup:
			inGroup = false
			out.WriteRune(')')
		case c == ',' && inGroup:
			out.WriteRune('|')
		case strings.ContainsRune(`\^$.|?+()[]`, c):
			out.WriteRune('\\')
			out.WriteRune(c)
		default:
			out.WriteRune(c)
		}
	}
	out.WriteString("$")
	return out.String()
}

// urlTestJS is a URL matcher as a JavaScript test of u: an exact URL, a
// glob (resolved against the base URL when relative), or a pattern.
func urlTestJS(p *Page, t TextMatch) string {
	if t.regex {
		return "new RegExp(" + jsString(t.source) + ", " + jsString(t.flags) + ").test(u)"
	}
	pattern := t.text
	if !strings.HasPrefix(pattern, "*") && !strings.Contains(pattern, "://") {
		pattern = p.resolveURL(pattern)
	}
	if strings.ContainsAny(pattern, "*{") {
		return "new RegExp(" + jsString(globToRegex(pattern)) + ").test(u)"
	}
	return "u === " + jsString(pattern)
}

// WaitForURL waits until the URL matches url (an exact URL, a ** glob, or a pattern).
func (p *Page) WaitForURL(url any) error {
	t, err := toTextMatch(url)
	if err != nil {
		return newError(KindUsage, "page.waitForURL: %v", err)
	}
	budget := p.currentTimeouts().Navigation
	deadline := time.Now().Add(budget)
	script := "(function(){var u=location.href;return [u, " + urlTestJS(p, t) + "];})()"
	now := ""
	for {
		if v, err := p.Evaluate(script); err == nil {
			if pair, ok := v.([]any); ok && len(pair) == 2 {
				if pair[1] == true {
					return nil
				}
				now, _ = pair[0].(string)
			}
		}
		if !time.Now().Before(deadline) {
			return newError(KindTimeout, "page.waitForURL: Timeout %dms exceeded; URL is %s", budget.Milliseconds(), now)
		}
		time.Sleep(urlPoll)
	}
}

// GoBack goes back in history; it returns once the URL changed (or at
// once when there is no history).
func (p *Page) GoBack() error { return p.historyMove(-1) }

// GoForward goes forward in history.
func (p *Page) GoForward() error { return p.historyMove(1) }

func (p *Page) historyMove(delta int) error {
	before, err := As[string](p.Evaluate("location.href"))
	if err != nil {
		return err
	}
	if _, err := p.Evaluate("(history.go(" + strconv.Itoa(delta) + "), 'ok')"); err != nil {
		return err
	}
	deadline := time.Now().Add(historySettle)
	for time.Now().Before(deadline) {
		time.Sleep(urlPoll)
		if now, err := As[string](p.Evaluate("location.href")); err == nil && now != before {
			break
		}
	}
	return nil
}

// Reload loads the current URL again.
func (p *Page) Reload() error {
	here, err := As[string](p.Evaluate("location.href"))
	if err != nil {
		return err
	}
	_, err = p.Goto(here)
	return err
}
