package testsurfer

// The line protocol to the vibesurfer daemon.
//
// A request is one line: `<primitive> [arg]... [--flag[=val]]...`. A
// response is optional `? warning` lines, an envelope (`@<token>` or
// `! CODE args`), body lines, and a blank line. A connection carries one
// request at a time, so calls take a connection from a pool: a call the
// daemon blocks on (a locator wait) never holds up the others.

import (
	"bufio"
	"io"
	"net"
	"os"
	"path/filepath"
	"runtime"
	"sort"
	"strings"
	"sync"
	"time"
)

// requestTimeout is above the daemon's own 60 s cap on any wait, so a
// timeout here means the daemon is stuck.
const requestTimeout = 70 * time.Second

// request is one wire line.
type request struct {
	primitive string
	args      []string
	flags     map[string]*string // nil value: a bare flag
}

func newRequest(primitive string, args ...string) *request {
	return &request{primitive: primitive, args: args, flags: map[string]*string{}}
}

func (r *request) arg(a string) *request {
	r.args = append(r.args, a)
	return r
}

func (r *request) flag(name string) *request {
	r.flags[name] = nil
	return r
}

func (r *request) flagValue(name, value string) *request {
	v := value
	r.flags[name] = &v
	return r
}

// escapeWire backslash-escapes what the line-framed, quote-aware wire
// would break on: `\` `"` LF CR TAB.
func escapeWire(s string) string {
	if !strings.ContainsAny(s, "\\\"\n\r\t") {
		return s
	}
	var b strings.Builder
	for _, c := range s {
		switch c {
		case '\\':
			b.WriteString(`\\`)
		case '"':
			b.WriteString(`\"`)
		case '\n':
			b.WriteString(`\n`)
		case '\r':
			b.WriteString(`\r`)
		case '\t':
			b.WriteString(`\t`)
		default:
			b.WriteRune(c)
		}
	}
	return b.String()
}

func quoteArg(escaped string) string {
	if escaped == "" || strings.ContainsAny(escaped, " \t") {
		return `"` + escaped + `"`
	}
	return escaped
}

// encode renders the request line, flags in sorted order as the
// reference encoder does.
func (r *request) encode() string {
	var b strings.Builder
	b.WriteString(r.primitive)
	for _, a := range r.args {
		b.WriteString(" ")
		b.WriteString(quoteArg(escapeWire(a)))
	}
	names := make([]string, 0, len(r.flags))
	for k := range r.flags {
		names = append(names, k)
	}
	sort.Strings(names)
	for _, k := range names {
		b.WriteString(" --")
		b.WriteString(k)
		if v := r.flags[k]; v != nil {
			b.WriteString("=")
			b.WriteString(quoteArg(escapeWire(*v)))
		}
	}
	b.WriteString("\n")
	return b.String()
}

// response is one answer from the daemon.
type response struct {
	token    string
	warnings []string
	body     []string
}

// resultLine is the JSON of a `result=` line (vs_engine, vs_locate,
// vs_inspect eval).
func (r *response) resultLine() (string, bool) {
	for _, l := range r.body {
		if v, ok := strings.CutPrefix(l, "result="); ok {
			return v, true
		}
	}
	return "", false
}

// afterResult is the lines after the `result=` line.
func (r *response) afterResult() []string {
	for i, l := range r.body {
		if strings.HasPrefix(l, "result=") {
			return r.body[i+1:]
		}
	}
	return nil
}

// tokenize splits an envelope's arguments on spaces and tabs, keeping a
// "..." span whole and stripping one layer of its quotes, as the
// reference tokenizer does.
func tokenize(s string) []string {
	var out []string
	for {
		s = strings.TrimLeft(s, " \t")
		if s == "" {
			return out
		}
		end, inQuotes := 0, false
		for end < len(s) {
			c := s[end]
			if c == '"' {
				inQuotes = !inQuotes
			} else if !inQuotes && (c == ' ' || c == '\t') {
				break
			}
			end++
		}
		tok := s[:end]
		if len(tok) >= 2 && tok[0] == '"' && tok[len(tok)-1] == '"' {
			tok = tok[1 : len(tok)-1]
		}
		out = append(out, tok)
		s = s[end:]
	}
}

type conn struct {
	rw     io.ReadWriteCloser
	reader *bufio.Reader
}

func dialDaemon(address string) (io.ReadWriteCloser, error) {
	if runtime.GOOS == "windows" {
		return os.OpenFile(address, os.O_RDWR, 0)
	}
	return net.Dial("unix", address)
}

func openConn(address string) (*conn, error) {
	rw, err := dialDaemon(address)
	if err != nil {
		return nil, err
	}
	return &conn{rw: rw, reader: bufio.NewReader(rw)}, nil
}

func (c *conn) roundTrip(line string) (*response, error) {
	if _, err := io.WriteString(c.rw, line); err != nil {
		return nil, newError(KindConnection, "vibesurfer daemon: %v", err)
	}
	resp := &response{}
	gotEnvelope := false
	var failure *Error
	for {
		raw, err := c.reader.ReadString('\n')
		if err != nil {
			return nil, newError(KindConnection, "vibesurfer daemon closed the connection")
		}
		l := strings.TrimRight(raw, "\r\n")
		if !gotEnvelope {
			switch {
			case l == "":
				continue
			case strings.HasPrefix(l, "?"):
				resp.warnings = append(resp.warnings, strings.TrimSpace(l[1:]))
				continue
			case strings.HasPrefix(l, "@"):
				resp.token = strings.TrimSpace(l[1:])
			case strings.HasPrefix(l, "!"):
				parts := tokenize(l[1:])
				code := "UNKNOWN"
				if len(parts) > 0 {
					code = parts[0]
					parts = parts[1:]
				}
				failure = daemonError(code, parts)
			default:
				return nil, newError(KindConnection, "vibesurfer sent %q", l)
			}
			gotEnvelope = true
			continue
		}
		if l == "" {
			break
		}
		resp.body = append(resp.body, l)
	}
	if failure != nil {
		return nil, failure
	}
	return resp, nil
}

// wire is a pool of connections to one daemon.
type wire struct {
	address string
	mu      sync.Mutex
	idle    []*conn
	closed  bool
}

// release returns c to the pool, or closes it once the pool is closed.
func (w *wire) release(c *conn) {
	w.mu.Lock()
	defer w.mu.Unlock()
	if w.closed {
		c.rw.Close()
		return
	}
	w.idle = append(w.idle, c)
}

func newWire(address string) *wire { return &wire{address: address} }

// call sends req and waits for its answer. An error envelope becomes a
// KindDaemon error.
func (w *wire) call(req *request) (*response, error) {
	w.mu.Lock()
	var c *conn
	if n := len(w.idle); n > 0 {
		c, w.idle = w.idle[n-1], w.idle[:n-1]
	}
	w.mu.Unlock()
	if c == nil {
		var err error
		if c, err = openConn(w.address); err != nil {
			return nil, newError(KindConnection, "vibesurfer daemon: %v", err)
		}
	}
	type result struct {
		resp *response
		err  error
	}
	done := make(chan result, 1)
	go func() {
		r, err := c.roundTrip(req.encode())
		done <- result{r, err}
	}()
	select {
	case r := <-done:
		if r.err == nil || IsKind(r.err, KindDaemon) {
			// An error envelope leaves the connection usable.
			w.release(c)
		} else {
			c.rw.Close()
		}
		return r.resp, r.err
	case <-time.After(requestTimeout):
		// A late answer would desync the connection: drop it.
		c.rw.Close()
		return nil, newError(KindConnection, "vibesurfer daemon did not answer %s within %ds", req.primitive, int(requestTimeout.Seconds()))
	}
}

func (w *wire) close() {
	w.mu.Lock()
	defer w.mu.Unlock()
	w.closed = true
	for _, c := range w.idle {
		c.rw.Close()
	}
	w.idle = nil
}

func reachable(address string) bool {
	rw, err := dialDaemon(address)
	if err != nil {
		return false
	}
	rw.Close()
	return true
}

// defaultAddress is the daemon's socket path on Unix. On Windows the
// pipe name is a hash of the socket path that only `vs socket` knows.
func defaultAddress() string {
	if runtime.GOOS == "windows" {
		return ""
	}
	home, err := os.UserHomeDir()
	if err != nil {
		return ""
	}
	return filepath.Join(home, ".vibesurfer", "daemon.sock")
}
