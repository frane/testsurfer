package testsurfer

// Locator queries: the chain of steps a locator stores, how a chain
// reads in messages (Playwright's notation, as the Node client prints
// it), and the wire form vibesurfer's page engine resolves.

import (
	"fmt"
	"regexp"
	"strconv"
	"strings"
)

// TextMatch is a text to match: a string, or a JavaScript regular
// expression (the page evaluates it, so it uses JavaScript's syntax and
// flags). Every argument that takes a text takes a string, a TextMatch
// from Re or ReFlags, or a *regexp.Regexp (its source, with a leading
// (?i) read as the i flag).
type TextMatch struct {
	text   string
	source string
	flags  string
	regex  bool
}

// Re is a JavaScript regular expression: Re("^Sign (in|up)$").
func Re(source string) TextMatch { return TextMatch{source: source, regex: true} }

// ReFlags is a JavaScript regular expression with flags: ReFlags("sign in", "i").
func ReFlags(source, flags string) TextMatch {
	return TextMatch{source: source, flags: flags, regex: true}
}

// Text is a plain string matcher.
func Text(s string) TextMatch { return TextMatch{text: s} }

// IsRegex reports whether the matcher is a pattern.
func (t TextMatch) IsRegex() bool { return t.regex }

// String is the matcher in Playwright's notation.
func (t TextMatch) String() string { return t.literal() }

// toTextMatch reads a string, TextMatch or *regexp.Regexp.
func toTextMatch(v any) (TextMatch, error) {
	switch x := v.(type) {
	case string:
		return Text(x), nil
	case TextMatch:
		return x, nil
	case *TextMatch:
		if x != nil {
			return *x, nil
		}
	case *regexp.Regexp:
		if x != nil {
			src := x.String()
			if rest, ok := strings.CutPrefix(src, "(?i)"); ok {
				return ReFlags(rest, "i"), nil
			}
			return Re(src), nil
		}
	}
	return TextMatch{}, fmt.Errorf("a text matcher must be a string, a TextMatch or a *regexp.Regexp, not %T", v)
}

// quote is a string in Playwright's locator notation: single quotes, escaped.
func quote(s string) string {
	return "'" + strings.ReplaceAll(strings.ReplaceAll(s, `\`, `\\`), "'", `\'`) + "'"
}

// literal is 'text' or /source/flags.
func (t TextMatch) literal() string {
	if t.regex {
		return "/" + t.source + "/" + t.flags
	}
	return quote(t.text)
}

// wire is the engine's matcher form; exact applies to strings only.
func (t TextMatch) wire(exact bool) map[string]any {
	if t.regex {
		return map[string]any{"re": []any{t.source, t.flags}}
	}
	return map[string]any{"s": t.text, "exact": exact}
}

// wirePlain is the assertion engine's form (no exact).
func (t TextMatch) wirePlain() map[string]any {
	if t.regex {
		return map[string]any{"re": []any{t.source, t.flags}}
	}
	return map[string]any{"s": t.text}
}

// Tristate is the value of ByRole.Checked and ByRole.Pressed: on, off or mixed.
type Tristate int

const (
	TristateFalse Tristate = iota + 1
	TristateTrue
	TristateMixed
)

func (t Tristate) json() any {
	switch t {
	case TristateTrue:
		return true
	case TristateFalse:
		return false
	}
	return "mixed"
}

func (t Tristate) text() string {
	switch t {
	case TristateTrue:
		return "true"
	case TristateFalse:
		return "false"
	}
	return "'mixed'"
}

// Tri is a *Tristate for ByRole: Tri(true), Tri(false).
func Tri(on bool) *Tristate {
	t := TristateFalse
	if on {
		t = TristateTrue
	}
	return &t
}

// Mixed is a *Tristate for ByRole.Checked or ByRole.Pressed: mixed.
func Mixed() *Tristate {
	t := TristateMixed
	return &t
}

// Bool is a *bool for an option.
func Bool(v bool) *bool { return &v }

// Int is an *int for an option.
func Int(v int) *int { return &v }

// ByRole holds the options of GetByRole, as Playwright's getByRole takes them.
type ByRole struct {
	// Name is the accessible name: a string matches as a case-insensitive
	// substring (whole and case-sensitive with Exact); a pattern as given.
	Name          any
	Exact         *bool
	Checked       *Tristate
	Disabled      *bool
	Expanded      *bool
	IncludeHidden *bool
	// Level is the heading level, from h1-h6 or aria-level.
	Level    *int
	Pressed  *Tristate
	Selected *bool
}

// roleOpts is ByRole with the name read.
type roleOpts struct {
	ByRole
	name *TextMatch
	// nameFull is a role= selector's [name="x"]: whole string, case-insensitive.
	nameFull bool
}

func (o roleOpts) describe() string {
	var parts []string
	if o.name != nil {
		parts = append(parts, "name: "+o.name.literal())
	}
	if o.Exact != nil {
		parts = append(parts, fmt.Sprintf("exact: %v", *o.Exact))
	}
	if o.Checked != nil {
		parts = append(parts, "checked: "+o.Checked.text())
	}
	if o.Disabled != nil {
		parts = append(parts, fmt.Sprintf("disabled: %v", *o.Disabled))
	}
	if o.Expanded != nil {
		parts = append(parts, fmt.Sprintf("expanded: %v", *o.Expanded))
	}
	if o.IncludeHidden != nil {
		parts = append(parts, fmt.Sprintf("includeHidden: %v", *o.IncludeHidden))
	}
	if o.Level != nil {
		parts = append(parts, fmt.Sprintf("level: %d", *o.Level))
	}
	if o.Pressed != nil {
		parts = append(parts, "pressed: "+o.Pressed.text())
	}
	if o.Selected != nil {
		parts = append(parts, fmt.Sprintf("selected: %v", *o.Selected))
	}
	if len(parts) == 0 {
		return ""
	}
	return ", { " + strings.Join(parts, ", ") + " }"
}

func (o roleOpts) wire() map[string]any {
	m := map[string]any{}
	if o.Checked != nil {
		m["checked"] = o.Checked.json()
	}
	if o.Disabled != nil {
		m["disabled"] = *o.Disabled
	}
	if o.Expanded != nil {
		m["expanded"] = *o.Expanded
	}
	if o.IncludeHidden != nil {
		m["includeHidden"] = *o.IncludeHidden
	}
	if o.Level != nil {
		m["level"] = *o.Level
	}
	if o.Pressed != nil {
		m["pressed"] = o.Pressed.json()
	}
	if o.Selected != nil {
		m["selected"] = *o.Selected
	}
	if o.name != nil {
		if !o.name.regex && o.nameFull {
			m["name"] = map[string]any{"s": o.name.text, "full": true}
		} else {
			m["name"] = o.name.wire(o.Exact != nil && *o.Exact)
		}
	}
	return m
}

// Filter holds the options of Locator.Filter, as Playwright's filter() takes them.
type Filter struct {
	// HasText keeps matches whose text contains this (case-insensitive) or matches the pattern.
	HasText any
	// HasNotText drops matches whose text contains this.
	HasNotText any
	// Has keeps matches that contain an element this locator matches.
	Has *Locator
	// HasNot drops matches that contain an element this locator matches.
	HasNot *Locator
	// Visible keeps only visible (true) or only hidden (false) matches.
	Visible *bool
}

// filter is a Filter with its matchers read.
type filter struct {
	hasText    *TextMatch
	hasNotText *TextMatch
	has        chain
	hasNot     chain
	visible    *bool
}

func (f filter) describe() string {
	var parts []string
	if f.hasText != nil {
		parts = append(parts, "hasText: "+f.hasText.literal())
	}
	if f.hasNotText != nil {
		parts = append(parts, "hasNotText: "+f.hasNotText.literal())
	}
	if f.has != nil {
		parts = append(parts, "has: "+f.has.describe())
	}
	if f.hasNot != nil {
		parts = append(parts, "hasNot: "+f.hasNot.describe())
	}
	if f.visible != nil {
		parts = append(parts, fmt.Sprintf("visible: %v", *f.visible))
	}
	return "filter({ " + strings.Join(parts, ", ") + " })"
}

func (f filter) wire() map[string]any {
	m := map[string]any{}
	if f.hasText != nil {
		m["hasText"] = f.hasText.wire(false)
	}
	if f.hasNotText != nil {
		m["hasNotText"] = f.hasNotText.wire(false)
	}
	if f.has != nil {
		m["has"] = f.has.wire()
	}
	if f.hasNot != nil {
		m["hasNot"] = f.hasNot.wire()
	}
	if f.visible != nil {
		m["visible"] = *f.visible
	}
	return m
}

type queryKind int

const (
	qRole queryKind = iota
	qText
	qLabel
	qCSS
	qXPath
	qAttr
	qAnd
	qOr
	qFrame
	qSelf
	qHandle
	qInvalid
)

// query is one kind of query a step runs.
type query struct {
	kind queryKind
	// role
	role string
	opts roleOpts
	// text, label, attr
	text                 TextMatch
	exact, light, legacy bool
	// css (sel), xpath (sel), invalid (sel is the selector)
	sel string
	// attr: get_by_test_id / placeholder / alt / title, and id=-style engines
	method, attr string
	// and, or
	left, right chain
	handle      uint64
	message     string
}

func (q *query) describe() string {
	switch q.kind {
	case qRole:
		return "getByRole(" + quote(q.role) + q.opts.describe() + ")"
	case qText:
		ex := ""
		if q.exact {
			ex = ", { exact: true }"
		}
		return "getByText(" + q.text.literal() + ex + ")"
	case qLabel:
		ex := ""
		if q.exact {
			ex = ", { exact: true }"
		}
		return "getByLabel(" + q.text.literal() + ex + ")"
	case qCSS:
		return "locator(" + quote(q.sel) + ")"
	case qXPath:
		return "locator(" + quote("xpath="+q.sel) + ")"
	case qAttr:
		if q.method == "locator" {
			v := q.text.text
			if q.text.regex {
				v = q.text.literal()
			}
			return "locator(" + quote(q.attr+"="+v) + ")"
		}
		ex := ""
		if q.exact && q.method != "getByTestId" {
			ex = ", { exact: true }"
		}
		return q.method + "(" + q.text.literal() + ex + ")"
	case qAnd:
		return q.left.describe() + ".and(" + q.right.describe() + ")"
	case qOr:
		return q.left.describe() + ".or(" + q.right.describe() + ")"
	case qFrame:
		return "contentFrame()"
	case qSelf:
		return ""
	case qInvalid:
		return q.sel
	case qHandle:
		return "ElementHandle"
	}
	return ""
}

func (q *query) wire() (map[string]any, error) {
	switch q.kind {
	case qRole:
		return map[string]any{"k": "role", "role": q.role, "o": q.opts.wire()}, nil
	case qText:
		return map[string]any{"k": "text", "t": q.text.wire(q.exact), "light": q.light, "legacy": q.legacy}, nil
	case qLabel:
		return map[string]any{"k": "label", "t": q.text.wire(q.exact)}, nil
	case qCSS:
		return map[string]any{"k": "css", "sel": q.sel, "light": q.light}, nil
	case qXPath:
		return map[string]any{"k": "xpath", "xp": q.sel}, nil
	case qAttr:
		return map[string]any{"k": "attr", "a": q.attr, "t": q.text.wire(q.exact),
			"testid": q.method == "getByTestId" || q.method == "locator"}, nil
	case qAnd, qOr:
		l, err := q.left.wireChecked()
		if err != nil {
			return nil, err
		}
		r, err := q.right.wireChecked()
		if err != nil {
			return nil, err
		}
		k := "and"
		if q.kind == qOr {
			k = "or"
		}
		return map[string]any{"k": k, "l": l, "r": r}, nil
	case qFrame:
		return map[string]any{"k": "frame"}, nil
	case qSelf:
		return map[string]any{"k": "self"}, nil
	case qHandle:
		return map[string]any{"k": "handle", "id": q.handle}, nil
	}
	return nil, fmt.Errorf("Error: %s", q.message)
}

// step is one link of a chain: a query, its filters, and an optional index.
type step struct {
	query   *query
	filters []filter
	// index is nth(); negative counts from the end (last() is -1).
	index *int
	// capture marks the part of a *css= capture selector.
	capture bool
}

func stepOf(q *query) step { return step{query: q} }

// chain is a locator's chain of steps.
type chain []step

// describe prints the chain in Playwright's notation:
// getByRole('button', { name: 'Go' }).first().
func (c chain) describe() string {
	out := ""
	for _, s := range c {
		part := s.query.describe()
		for _, f := range s.filters {
			part += "." + f.describe()
		}
		if s.index != nil {
			switch *s.index {
			case 0:
				part += ".first()"
			case -1:
				part += ".last()"
			default:
				part += ".nth(" + strconv.Itoa(*s.index) + ")"
			}
		}
		switch {
		case out == "":
			out = strings.TrimLeft(part, ".")
		case strings.HasPrefix(part, "."):
			out += part
		default:
			out += "." + part
		}
	}
	return out
}

// wireChecked is the chain in the engine's wire form; an unparsable
// selector fails here.
func (c chain) wireChecked() ([]any, error) {
	steps := make([]any, 0, len(c))
	for i, s := range c {
		if s.capture && s.index != nil {
			return nil, fmt.Errorf("Error: Can't query n-th element in a request with the capture.")
		}
		q, err := s.query.wire()
		if err != nil {
			return nil, err
		}
		// A frame hop names its <iframe> locator in errors.
		if s.query.kind == qFrame {
			q["d"] = c[:i].describe()
		}
		fs := make([]any, len(s.filters))
		for j, f := range s.filters {
			fs[j] = f.wire()
		}
		var idx any
		if s.index != nil {
			idx = *s.index
		}
		steps = append(steps, map[string]any{"q": q, "f": fs, "i": idx})
	}
	return steps, nil
}

// wire is the wire form for nested chains, where an error surfaces later.
func (c chain) wire() []any {
	w, err := c.wireChecked()
	if err != nil {
		return []any{}
	}
	return w
}

func (c chain) then(s step) chain {
	out := make(chain, 0, len(c)+1)
	return append(append(out, c...), s)
}

func (c chain) thenAll(more chain) chain {
	out := make(chain, 0, len(c)+len(more))
	return append(append(out, c...), more...)
}

// withLast is the chain with f applied to a copy of its last step (an
// index, a filter), or a self step added when that step has an index.
func (c chain) withLast(f func(*step)) chain {
	out := make(chain, len(c), len(c)+1)
	copy(out, c)
	if len(out) == 0 || out[len(out)-1].index != nil {
		out = append(out, stepOf(&query{kind: qSelf}))
	}
	last := out[len(out)-1]
	last.filters = append([]filter(nil), last.filters...)
	f(&last)
	out[len(out)-1] = last
	return out
}

func invalidQuery(selector, message string) *query {
	return &query{kind: qInvalid, sel: selector, message: message}
}
