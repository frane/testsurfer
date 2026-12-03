package testsurfer

// Calls into vibesurfer's page engine: vs_engine for one call,
// vs_locate for a locator request the daemon may wait on.

import (
	"encoding/json"
	"strconv"
	"time"
)

// locateChunk is the longest single vs_locate wait; longer ones are
// several, so each stays inside the wire's request timeout.
const locateChunk = 30 * time.Second

// enginePageError is a page error as the engine reports it.
type enginePageError struct {
	Name    string `json:"name"`
	Message string `json:"message"`
}

// toError prints a page exception as Playwright does: TypeError: Load failed.
func (e enginePageError) toError() *Error {
	msg := e.Message
	if e.Name != "" && e.Name != "Error" {
		msg = e.Name + ": " + e.Message
	}
	return &Error{Kind: KindPage, Message: msg}
}

// locateReply is what vs_locate answers (vibesurfer docs/PRIMITIVES.md 19c).
type locateReply struct {
	K       string           `json:"k"`
	V       any              `json:"v"`
	N       *uint64          `json:"n"`
	Why     *string          `json:"why"`
	Strict  []string         `json:"strict"`
	Timeout bool             `json:"timeout"`
	Sample  any              `json:"sample"`
	Clicks  *uint32          `json:"clicks"`
	U       *string          `json:"u"`
	E       *enginePageError `json:"e"`
	Gone    bool             `json:"gone"`
	// With a click: the page's token after it, and its tree change.
	token  string
	change []string
}

func (r *locateReply) is(k string) bool { return r.K == k }

// locateRequest is a locator request: the chain in wire form, an op and its arguments.
type locateRequest struct {
	steps []any
	op    string
	args  any
	many  bool
	first bool
}

// locateOptions say how a locate call runs.
type locateOptions struct {
	// fn is a function source the op calls.
	fn   string
	wait bool
	// timeout zero waits without a limit.
	timeout time.Duration
	// handlers are locator chains whose appearance interrupts the wait.
	handlers []any
	// click clicks the found point (op clickPoint).
	click map[string]any
}

func gone() *Error {
	return &Error{Kind: KindContextDestroyed, Message: "Execution context was destroyed, most likely because of a navigation"}
}

// engineCall runs body (an expression that may use the engine as E) in
// the page, or the subframe with URL frame; its value, decoded.
func (p *Page) engineCall(body, frame string) (any, error) {
	pageID, err := p.ensureOpen()
	if err != nil {
		return nil, err
	}
	req := newRequest("vs_engine", pageID, body).flagValue("session", p.sessionID)
	if frame != "" {
		req.flagValue("frame", frame)
	}
	resp, err := p.wire.call(req)
	if err != nil {
		return nil, err
	}
	line, ok := resp.resultLine()
	if !ok {
		return nil, newError(KindDaemon, "vs_engine sent no result")
	}
	raw, err := parseJSON(line)
	if err != nil {
		return nil, err
	}
	r, _ := raw.(map[string]any)
	if r == nil || r["gone"] == true {
		return nil, gone()
	}
	if frame == "" {
		if u, ok := r["u"].(string); ok {
			p.noteLocation(u)
		}
	}
	if e, ok := r["e"]; ok {
		var pe enginePageError
		if m, ok := e.(map[string]any); ok {
			pe.Name, _ = m["name"].(string)
			pe.Message, _ = m["message"].(string)
		}
		return nil, pe.toError()
	}
	return decodeValue(r["v"]), nil
}

// locate sends one locator request; with wait, the daemon retries
// until the element is ready (see locateReply).
func (p *Page) locate(req *locateRequest, opts *locateOptions) (*locateReply, error) {
	pageID, err := p.ensureOpen()
	if err != nil {
		return nil, err
	}
	var deadline time.Time
	if opts.timeout > 0 {
		deadline = time.Now().Add(opts.timeout)
	}
	for {
		chunk := locateChunk
		if !deadline.IsZero() {
			chunk = time.Until(deadline)
			if chunk < time.Millisecond {
				chunk = time.Millisecond
			}
			if chunk > locateChunk {
				chunk = locateChunk
			}
		}
		body := map[string]any{"steps": req.steps, "op": req.op, "args": req.args, "wait": opts.wait}
		if req.many {
			body["many"] = true
		}
		if req.first {
			body["first"] = true
		}
		if opts.fn != "" {
			body["fn"] = opts.fn
		}
		if len(opts.handlers) > 0 {
			body["handlers"] = opts.handlers
		}
		if opts.click != nil {
			body["click"] = opts.click
		}
		var timeout int64
		if opts.wait {
			timeout = chunk.Milliseconds()
		}
		call := newRequest("vs_locate", pageID, jsonText(body)).
			flagValue("session", p.sessionID).
			flagValue("timeout", strconv.FormatInt(timeout, 10))
		resp, err := p.wire.call(call)
		if err != nil {
			return nil, err
		}
		line, ok := resp.resultLine()
		if !ok {
			return nil, newError(KindDaemon, "vs_locate sent no result")
		}
		var r locateReply
		if err := json.Unmarshal([]byte(line), &r); err != nil {
			return nil, newError(KindDaemon, "vibesurfer sent a reply testsurfer cannot read: %v", err)
		}
		if r.Gone {
			return nil, gone()
		}
		if r.U != nil {
			p.noteLocation(*r.U)
		}
		if r.E != nil {
			return nil, r.E.toError()
		}
		r.V = decodeValue(r.V)
		r.Sample = decodeValue(r.Sample)
		if r.Clicks != nil {
			r.token = resp.token
			r.change = append([]string(nil), resp.afterResult()...)
		}
		// A chunk of a longer wait ran out: wait on.
		if r.Timeout && (deadline.IsZero() || time.Now().Before(deadline)) {
			continue
		}
		return &r, nil
	}
}
