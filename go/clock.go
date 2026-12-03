package testsurfer

// Playwright's Clock: fake time in the page, done by the daemon (vs_clock).

import (
	"encoding/base64"
	"strconv"
	"strings"
	"time"
)

// Clock is fake time for a page or every page of a context.
type Clock struct {
	page *Page
	ctx  *BrowserContext
}

// clockMillis reads a point in time: Unix milliseconds (int, int64), a
// time.Time, or an ISO 8601 string.
func clockMillis(t any) (int64, error) {
	switch x := t.(type) {
	case int:
		return int64(x), nil
	case int64:
		return x, nil
	case time.Time:
		return x.UnixMilli(), nil
	case string:
		if ms, ok := isoMillis(x); ok {
			return ms, nil
		}
		return 0, newError(KindUsage, "clock: not a time: %q", x)
	}
	return 0, newError(KindUsage, "clock: a time is Unix milliseconds, a time.Time or an ISO 8601 string, not %T", t)
}

// isoMillis reads 2024-02-02T08:00:00Z (or with an offset or fraction) as Unix milliseconds.
func isoMillis(s string) (int64, bool) {
	for _, layout := range []string{time.RFC3339Nano, "2006-01-02T15:04:05", "2006-01-02T15:04", "2006-01-02"} {
		if t, err := time.Parse(layout, s); err == nil {
			return t.UnixMilli(), true
		}
	}
	return 0, false
}

// spanMillis reads a span: "01:00" or "02:34:10" or "30" (seconds).
func spanMillis(s string) (int64, error) {
	var ms int64
	for _, p := range strings.Split(s, ":") {
		n, err := strconv.ParseInt(strings.TrimSpace(p), 10, 64)
		if err != nil {
			return 0, newError(KindUsage, "clock: not a duration: %q", s)
		}
		ms = ms*60 + n
	}
	return ms * 1000, nil
}

func (c *Clock) run(op map[string]any) error {
	arg := base64.StdEncoding.EncodeToString([]byte(jsonText(op)))
	if c.page != nil {
		id, err := c.page.ensureOpen()
		if err != nil {
			return err
		}
		_, err = c.page.wire.call(newRequest("vs_clock", arg).flagValue("session", c.page.sessionID).flagValue("page", id))
		return err
	}
	_, err := c.ctx.browser.wire.call(newRequest("vs_clock", arg).flagValue("session", c.ctx.sessionID))
	return err
}

// Install fakes Date, timers, animation frames and performance.now,
// from time (now when omitted).
func (c *Clock) Install(at ...any) error {
	op := map[string]any{"kind": "install"}
	if len(at) > 0 {
		ms, err := clockMillis(at[0])
		if err != nil {
			return err
		}
		op["time"] = ms
	}
	return c.run(op)
}

// FastForward jumps ahead by d, firing each due timer at most once.
func (c *Clock) FastForward(d time.Duration) error {
	return c.run(map[string]any{"kind": "fastForward", "ms": d.Milliseconds()})
}

// FastForwardSpan is FastForward with a span such as "01:00:00".
func (c *Clock) FastForwardSpan(span string) error {
	ms, err := spanMillis(span)
	if err != nil {
		return err
	}
	return c.run(map[string]any{"kind": "fastForward", "ms": ms})
}

// RunFor advances by d, firing every timer that comes due on the way.
func (c *Clock) RunFor(d time.Duration) error {
	return c.run(map[string]any{"kind": "runFor", "ms": d.Milliseconds()})
}

// PauseAt advances to t, firing timers on the way, and stops the clock there.
func (c *Clock) PauseAt(t any) error {
	ms, err := clockMillis(t)
	if err != nil {
		return err
	}
	return c.run(map[string]any{"kind": "pauseAt", "time": ms})
}

// Resume lets a paused clock run again.
func (c *Clock) Resume() error { return c.run(map[string]any{"kind": "resume"}) }

// SetFixedTime makes Date.now() and new Date() always answer t; timers run as usual.
func (c *Clock) SetFixedTime(t any) error {
	ms, err := clockMillis(t)
	if err != nil {
		return err
	}
	return c.run(map[string]any{"kind": "fixed", "time": ms})
}

// SetSystemTime changes the wall-clock time without firing timers.
func (c *Clock) SetSystemTime(t any) error {
	ms, err := clockMillis(t)
	if err != nil {
		return err
	}
	return c.run(map[string]any{"kind": "system", "time": ms})
}

// Clock is fake time for this page.
func (p *Page) Clock() *Clock { return &Clock{page: p} }

// Clock is fake time for every page of the context.
func (c *BrowserContext) Clock() *Clock { return &Clock{ctx: c} }
