package testsurfer

// Web-first assertions. Each matcher sends vibesurfer a read and a test
// (engine/src/expect.ts); the daemon polls until the assertion holds or
// the expect timeout passes, and a failure prints Playwright's message.
//
//	testsurfer.Expect(page.Locator("#status")).ToHaveText("Saved")
//	testsurfer.Expect(page.Locator("li")).Not().ToHaveCount(0)
//	testsurfer.Expect(page.Locator("h1")).ToHaveText(testsurfer.Re("^Welcome"))

import (
	"encoding/json"
	"fmt"
	"reflect"
	"strings"
	"time"
)

// Expect makes assertions on a locator.
func Expect(l *Locator) *LocatorAssertions { return &LocatorAssertions{locator: l} }

// ExpectPage makes assertions on a page.
func ExpectPage(p *Page) *PageAssertions { return &PageAssertions{page: p} }

// Poll is a value assertion that polls; see ExpectPoll.
type Poll[T any] struct {
	read      func() (T, error)
	timeout   time.Duration
	intervals []time.Duration
}

// ExpectPoll polls read until its value passes, as Playwright's
// expect.poll: ExpectPoll(page.Title).ToEqual("Done").
func ExpectPoll[T any](read func() (T, error)) *Poll[T] {
	return &Poll[T]{read: read, timeout: 5 * time.Second,
		intervals: []time.Duration{100 * time.Millisecond, 250 * time.Millisecond, 500 * time.Millisecond, time.Second}}
}

// WithTimeout polls this long instead of 5 s.
func (p *Poll[T]) WithTimeout(timeout time.Duration) *Poll[T] {
	p.timeout = timeout
	return p
}

// WithIntervals sets the pauses between reads; the last repeats.
func (p *Poll[T]) WithIntervals(intervals ...time.Duration) *Poll[T] {
	if len(intervals) > 0 {
		p.intervals = intervals
	}
	return p
}

// ToEqual waits until the value deeply equals want.
func (p *Poll[T]) ToEqual(want T) error {
	deadline := time.Now().Add(p.timeout)
	var last *T
	var lastErr error
	tried := false
	for attempt := 0; ; attempt++ {
		v, err := p.read()
		tried = true
		if err == nil && reflect.DeepEqual(v, want) {
			return nil
		}
		if err == nil {
			last, lastErr = &v, nil
		} else {
			last, lastErr = nil, err
		}
		if !time.Now().Before(deadline) {
			break
		}
		time.Sleep(p.intervals[min(attempt, len(p.intervals)-1)])
	}
	received := "nothing"
	switch {
	case lastErr != nil:
		received = "error: " + lastErr.Error()
	case last != nil:
		received = fmt.Sprintf("%#v", *last)
	case !tried:
	}
	return newError(KindAssertion, "expect.poll: Timeout %dms exceeded.\n\nExpected: %#v\nReceived: %s\n", p.timeout.Milliseconds(), want, received)
}

// spec says what a matcher's header and lines print.
type spec struct {
	name string
	// arg goes in the parentheses: expected or nothing.
	arg           string
	expected      string
	expectedLabel string
	receivedLabel string
}

func newSpec(name, arg, expected string) spec { return spec{name: name, arg: arg, expected: expected} }

func (s spec) labels(expected, received string) spec {
	s.expectedLabel, s.receivedLabel = expected, received
	return s
}

// sample is one reading of the page, as a failure prints it.
type sample struct {
	found    bool
	received *string
	// diff replaces the Expected/Received lines (array matchers).
	diff *string
	log  []string
}

func strp(s string) *string { return &s }

// engineSample is a reading as vibesurfer's engine reports it.
type engineSample struct {
	Found     bool    `json:"found"`
	MissingOk bool    `json:"missingOk"`
	R         any     `json:"r"`
	N         *uint64 `json:"n"`
	P         *string `json:"p"`
	// M is, per item of a list test, whether it matched.
	M []bool `json:"m"`
}

func jsonString(s string) string { return jsonText(s) }

// showText shows a string as Playwright shows a value: JSON for strings, /re/ for patterns.
func showText(t TextMatch) string {
	if t.regex {
		return t.literal()
	}
	return jsonString(t.text)
}

func show(v any) string {
	if v == nil {
		return "null"
	}
	return jsonText(v)
}

// normalizeText is Playwright's text normalization: zero-width
// characters out, whitespace collapsed.
func normalizeText(s string) string {
	s = strings.NewReplacer("​", "", "­", "").Replace(s)
	return strings.Join(strings.Fields(s), " ")
}

// arrayDiff is a jest-style diff of two string lists, as Playwright prints array mismatches.
func arrayDiff(expected []TextMatch, received []string, matched []bool) string {
	var lines []string
	minus, plus := 0, 0
	for i := 0; i < max(len(expected), len(received)); i++ {
		hasE, hasR := i < len(expected), i < len(received)
		if hasE && hasR && i < len(matched) && matched[i] {
			lines = append(lines, "    "+jsonString(received[i])+",")
			continue
		}
		if hasE {
			lines = append(lines, "-   "+showText(expected[i])+",")
			minus++
		}
		if hasR {
			lines = append(lines, "+   "+jsonString(received[i])+",")
			plus++
		}
	}
	out := []string{fmt.Sprintf("- Expected  - %d", minus), fmt.Sprintf("+ Received  + %d", plus), "", "  Array ["}
	out = append(out, lines...)
	out = append(out, "  ]")
	return strings.Join(out, "\n")
}

// arrayOut is an array matcher's printed result: a diff, or plain lines when negated.
func arrayOut(expected []TextMatch, received []string, matched []bool, negated bool) sample {
	if negated {
		if received == nil {
			received = []string{}
		}
		return sample{found: true, received: strp(jsonText(received))}
	}
	return sample{found: true, diff: strp(arrayDiff(expected, received, matched))}
}

func resolvedLog(n uint64) []string {
	s := "s"
	if n == 1 {
		s = ""
	}
	return []string{fmt.Sprintf("locator resolved to %d element%s", n, s)}
}

func listJSON(items []TextMatch) string {
	shown := make([]string, len(items))
	for i, t := range items {
		if t.regex {
			shown[i] = t.literal()
		} else {
			shown[i] = t.text
		}
	}
	return jsonText(shown)
}

// render is the failure message, in Playwright's layout.
func render(subject, locator string, s spec, negated bool, timeout time.Duration, last *sample, errLine, custom string) string {
	not := ""
	if negated {
		not = "not."
	}
	ms := timeout.Milliseconds()
	var out []string
	if custom != "" {
		out = append(out, custom, "")
	}
	out = append(out, fmt.Sprintf("expect(%s).%s%s(%s) failed", subject, not, s.name, s.arg), "")
	expected := s.expected
	if negated && !strings.HasPrefix(s.expected, "predicate to") {
		expected = "not " + expected
	}
	loc := func(sep string) {
		if locator != "" {
			out = append(out, "Locator:"+sep+locator)
		}
	}
	switch {
	case errLine != "":
		loc(" ")
		out = append(out, "Expected: "+expected, errLine)
	case last == nil || !last.found:
		loc(" ")
		out = append(out, "Expected: "+expected, fmt.Sprintf("Timeout: %dms", ms), "Error: element(s) not found")
	case last.diff != nil:
		loc(" ")
		out = append(out, fmt.Sprintf("Timeout: %dms", ms), *last.diff)
	default:
		received := ""
		if last.received != nil {
			received = *last.received
		}
		el, rl := s.expectedLabel, s.receivedLabel
		if el == "" {
			el = "Expected"
		}
		if rl == "" {
			rl = "Received"
		}
		if el == "Expected" && rl == "Received" {
			loc("  ")
			out = append(out, "Expected: "+expected, "Received: "+received, fmt.Sprintf("Timeout:  %dms", ms))
		} else {
			// Playwright aligns the two values, except in a negated message.
			w := 0
			if !negated {
				w = max(len(el), len(rl)) + 2
			}
			label := func(l string) string {
				if w > 0 {
					return fmt.Sprintf("%-*s", w, l+":")
				}
				return l + ": "
			}
			loc(" ")
			out = append(out, label(el)+expected, label(rl)+received, fmt.Sprintf("Timeout: %dms", ms))
		}
	}
	notWord := ""
	if negated {
		notWord = "not "
	}
	log := []string{fmt.Sprintf("Expect \"%s%s\" with timeout %dms", notWord, s.name, ms)}
	if locator != "" {
		log = append(log, "waiting for "+locator)
	}
	if last != nil {
		log = append(log, last.log...)
	}
	if last != nil && errLine == "" && last.found && last.diff == nil && last.received != nil {
		r := *last.received
		v := r
		if !(strings.HasPrefix(r, `"`) || strings.HasPrefix(r, "[") || strings.HasPrefix(r, "{")) {
			v = jsonString(r)
		}
		log = append(log, "  - unexpected value "+v)
	}
	out = append(out, "", "Call log:")
	for _, l := range log {
		if strings.HasPrefix(l, "  ") {
			out = append(out, "  "+l)
		} else {
			out = append(out, "  - "+l)
		}
	}
	out = append(out, "")
	return strings.Join(out, "\n")
}

// errorLine prints an error during an assertion as one "Error: ..."
// line, and says whether it is fatal.
func errorLine(err error) (string, bool) {
	e, ok := err.(*Error)
	if !ok {
		e = &Error{Kind: KindUsage, Message: err.Error()}
	}
	fatal := e.Kind == KindStrictMode || strings.HasPrefix(e.Message, "Error: ")
	msg := strings.TrimRight(e.Message, "\n")
	// "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
	bare := msg
	if i := strings.Index(msg, ": Error: "); i >= 0 && !strings.Contains(msg[:i], " ") {
		bare = msg[i+2:]
	}
	if strings.HasPrefix(bare, "Error: ") {
		return bare, fatal
	}
	stripped := bare
	if i := strings.Index(bare, ": "); i >= 0 && !strings.Contains(bare[:i], " ") {
		stripped = bare[i+2:]
	}
	return "Error: " + stripped, fatal
}

// check is what an assertion asks the engine: a read and a test.
type check struct {
	read      map[string]any
	test      map[string]any
	missingOk bool
}

// LocatorAssertions are assertions on a locator; see Expect.
type LocatorAssertions struct {
	locator *Locator
	negated bool
	timeout time.Duration
	message string
}

func (a *LocatorAssertions) copy() *LocatorAssertions {
	c := *a
	return &c
}

// Not is the opposite assertion.
func (a *LocatorAssertions) Not() *LocatorAssertions {
	c := a.copy()
	c.negated = !c.negated
	return c
}

// WithTimeout polls this long instead of the expect timeout.
func (a *LocatorAssertions) WithTimeout(timeout time.Duration) *LocatorAssertions {
	c := a.copy()
	c.timeout = timeout
	return c
}

// WithMessage prints message above the failure.
func (a *LocatorAssertions) WithMessage(message string) *LocatorAssertions {
	c := a.copy()
	c.message = message
	return c
}

func (a *LocatorAssertions) budget() time.Duration {
	if a.timeout > 0 {
		return a.timeout
	}
	return a.locator.page.currentTimeouts().Expect
}

func (a *LocatorAssertions) fail(s spec, last *sample, errLine string) error {
	return &Error{Kind: KindAssertion, Message: render("locator", a.locator.String(), s, a.negated, a.budget(), last, errLine, a.message)}
}

// run sends the check, lets the daemon poll it, and renders a failure.
func (a *LocatorAssertions) run(s spec, c check, toSample func(*engineSample) sample) error {
	budget := a.budget()
	deadline := time.Now().Add(budget)
	args := map[string]any{"read": c.read, "test": c.test, "missingOk": c.missingOk, "not": a.negated}
	req, err := a.locator.request("expect", args)
	if err != nil {
		line, _ := errorLine(err)
		return a.fail(s, nil, line)
	}
	req.many = true
	for {
		left := max(time.Until(deadline), time.Millisecond)
		r, err := a.locator.page.locateWaiting(req, left, "", nil)
		if err != nil {
			line, fatal := errorLine(err)
			if fatal || !time.Now().Before(deadline) {
				return a.fail(s, nil, line)
			}
			// Not fatal (a navigation under the call): wait on.
			time.Sleep(50 * time.Millisecond)
			continue
		}
		if r.is("ok") {
			return nil
		}
		if r.is("strict") {
			line, _ := errorLine(a.locator.strictError("expect."+s.name, r))
			return a.fail(s, nil, line)
		}
		var es engineSample
		if raw, err := json.Marshal(r.Sample); err == nil {
			_ = json.Unmarshal(raw, &es)
		}
		if !es.Found && !es.MissingOk {
			return a.fail(s, &sample{}, "")
		}
		out := toSample(&es)
		if out.log == nil && es.P != nil {
			out.log = []string{"locator resolved to " + *es.P}
		}
		return a.fail(s, &out, "")
	}
}

// state asserts a boolean element state: it passes when op reads want.
func (a *LocatorAssertions) state(name, yes, no, op string, want bool) error {
	e := no
	if want {
		e = yes
	}
	c := check{read: map[string]any{"op": op}, test: map[string]any{"t": "eq", "v": want}}
	return a.run(newSpec(name, "", e), c, func(s *engineSample) sample {
		r := no
		if s.R == true {
			r = yes
		}
		return sample{found: true, received: strp(r)}
	})
}

func visibleWord(s *engineSample) *string {
	if s.R == true {
		return strp("visible")
	}
	return strp("hidden")
}

// ToBeVisible asserts the element is visible.
func (a *LocatorAssertions) ToBeVisible() error {
	c := check{read: map[string]any{"op": "visible"}, test: map[string]any{"t": "eq", "v": true}, missingOk: a.negated}
	return a.run(newSpec("toBeVisible", "", "visible"), c, func(s *engineSample) sample {
		return sample{found: s.Found, received: visibleWord(s)}
	})
}

// ToBeHidden asserts the element is hidden or absent.
func (a *LocatorAssertions) ToBeHidden() error {
	c := check{read: map[string]any{"op": "visible"}, test: map[string]any{"t": "eq", "v": false}, missingOk: !a.negated}
	return a.run(newSpec("toBeHidden", "", "hidden"), c, func(s *engineSample) sample {
		return sample{found: s.Found, received: visibleWord(s)}
	})
}

// ToBeAttached asserts the element is in the document.
func (a *LocatorAssertions) ToBeAttached() error {
	c := check{read: map[string]any{"op": "count", "many": true}, test: map[string]any{"t": "attached", "v": true}}
	return a.run(newSpec("toBeAttached", "", "attached"), c, func(s *engineSample) sample {
		r := "detached"
		if s.N != nil && *s.N > 0 {
			r = "attached"
		}
		return sample{found: true, received: strp(r)}
	})
}

// ToBeChecked asserts a checkbox or radio is checked.
func (a *LocatorAssertions) ToBeChecked() error { return a.checked(true) }

// ToBeUnchecked asserts a checkbox or radio is unchecked.
func (a *LocatorAssertions) ToBeUnchecked() error { return a.checked(false) }

func (a *LocatorAssertions) checked(want bool) error {
	word := func(c bool) string {
		if c {
			return "checked"
		}
		return "unchecked"
	}
	arg := ""
	if !want {
		arg = "{ checked: false }"
	}
	c := check{read: map[string]any{"op": "checkedMixed"}, test: map[string]any{"t": "checked", "want": want}}
	return a.run(newSpec("toBeChecked", arg, word(want)), c, func(s *engineSample) sample {
		m, _ := s.R.(map[string]any)
		if b, ok := m["c"].(bool); ok {
			return sample{found: true, received: strp(word(b))}
		}
		return sample{}
	})
}

// ToBeDisabled asserts the element is disabled.
func (a *LocatorAssertions) ToBeDisabled() error {
	return a.state("toBeDisabled", "disabled", "enabled", "disabled", true)
}

// ToBeEnabled asserts the element is enabled.
func (a *LocatorAssertions) ToBeEnabled() error {
	return a.state("toBeEnabled", "disabled", "enabled", "disabled", false)
}

// ToBeEditable asserts the element is editable.
func (a *LocatorAssertions) ToBeEditable() error {
	return a.state("toBeEditable", "editable", "readOnly", "editable", true)
}

// ToBeFocused asserts the element has focus.
func (a *LocatorAssertions) ToBeFocused() error {
	return a.state("toBeFocused", "focused", "inactive", "focused", true)
}

// ToBeEmpty asserts the element has no text (or an input no value).
func (a *LocatorAssertions) ToBeEmpty() error {
	return a.state("toBeEmpty", "empty", "notEmpty", "empty", true)
}

// ToBeInViewport asserts the element intersects the viewport (by at
// least ratio, when given).
func (a *LocatorAssertions) ToBeInViewport(ratio ...float64) error {
	var min any
	arg := ""
	if len(ratio) > 0 {
		min = ratio[0]
		arg = fmt.Sprintf("{ ratio: %s }", fmtNum(ratio[0]))
	}
	c := check{read: map[string]any{"op": "inViewport"}, test: map[string]any{"t": "ratio", "min": min}}
	return a.run(newSpec("toBeInViewport", arg, "in viewport"), c, func(s *engineSample) sample {
		f, _ := s.R.(float64)
		return sample{found: true, received: strp("viewport ratio " + fmtNum(f))}
	})
}

// TextAssertOptions are the options of the text matchers.
type TextAssertOptions struct {
	IgnoreCase *bool
	// UseInnerText compares innerText instead of textContent.
	UseInnerText bool
}

func ignoreCase(o TextAssertOptions) any {
	if o.IgnoreCase == nil {
		return nil
	}
	return *o.IgnoreCase
}

// toMatches reads a list of matchers: a []string, a []TextMatch, or a []any of either.
func toMatches(v any) ([]TextMatch, error) {
	switch x := v.(type) {
	case []string:
		out := make([]TextMatch, len(x))
		for i, s := range x {
			out[i] = Text(s)
		}
		return out, nil
	case []TextMatch:
		return x, nil
	case []any:
		out := make([]TextMatch, len(x))
		for i, e := range x {
			t, err := toTextMatch(e)
			if err != nil {
				return nil, err
			}
			out[i] = t
		}
		return out, nil
	}
	return nil, fmt.Errorf("expected texts must be a []string, a []TextMatch or a []any, not %T", v)
}

// ToHaveText asserts the element's text equals expected
// (whitespace-normalized) or matches the pattern. Given a list
// ([]string, []TextMatch), it asserts the matches' texts, one per
// element, in order.
func (a *LocatorAssertions) ToHaveText(expected any, options ...TextAssertOptions) error {
	return a.textOrTexts("toHaveText", expected, false, firstOr(options))
}

// ToContainText asserts the element's text contains expected or
// matches the pattern; given a list, matches whose texts contain the
// expected ones, in order.
func (a *LocatorAssertions) ToContainText(expected any, options ...TextAssertOptions) error {
	return a.textOrTexts("toContainText", expected, true, firstOr(options))
}

func (a *LocatorAssertions) textOrTexts(name string, expected any, substring bool, o TextAssertOptions) error {
	switch expected.(type) {
	case []string, []TextMatch, []any:
		list, err := toMatches(expected)
		if err != nil {
			return newError(KindUsage, "expect.%s: %v", name, err)
		}
		return a.texts(name, list, substring, o)
	}
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.%s: %v", name, err)
	}
	return a.text(name, t, substring, o)
}

func (a *LocatorAssertions) text(name string, expected TextMatch, substring bool, o TextAssertOptions) error {
	s := newSpec(name, "expected", showText(expected))
	if expected.regex {
		s = s.labels("Expected pattern", "Received string")
	} else if substring {
		s = s.labels("Expected substring", "Received string")
	}
	op := "elText"
	if o.UseInnerText {
		op = "innerText"
	}
	c := check{read: map[string]any{"op": op},
		test: map[string]any{"t": "text", "e": expected.wirePlain(), "substring": substring, "ignoreCase": ignoreCase(o)}}
	return a.run(s, c, func(es *engineSample) sample {
		t, _ := es.R.(string)
		if !expected.regex {
			t = normalizeText(t)
		}
		return sample{found: true, received: strp(jsonString(t))}
	})
}

func (a *LocatorAssertions) texts(name string, expected []TextMatch, substring bool, o TextAssertOptions) error {
	op := "elTexts"
	if o.UseInnerText {
		op = "innerTexts"
	}
	wire := make([]any, len(expected))
	for i, t := range expected {
		wire[i] = t.wirePlain()
	}
	c := check{read: map[string]any{"op": op, "many": true},
		test: map[string]any{"t": "texts", "e": wire, "substring": substring, "ignoreCase": ignoreCase(o)}}
	return a.run(newSpec(name, "expected", listJSON(expected)), c, func(es *engineSample) sample {
		texts, _ := As[[]string](es.R, nil)
		out := arrayOut(expected, texts, es.M, a.negated)
		out.log = resolvedLog(uint64(len(texts)))
		return out
	})
}

// ToHaveValue asserts the field's value equals expected exactly, or matches the pattern.
func (a *LocatorAssertions) ToHaveValue(expected any) error {
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveValue: %v", err)
	}
	c := check{read: map[string]any{"op": "value"}, test: map[string]any{"t": "text", "e": t.wirePlain(), "normalize": false}}
	return a.run(newSpec("toHaveValue", "expected", showText(t)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveValues asserts a multi-select's selected values ([]string or []TextMatch).
func (a *LocatorAssertions) ToHaveValues(expected any) error {
	list, err := toMatches(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveValues: %v", err)
	}
	wire := make([]any, len(list))
	for i, t := range list {
		wire[i] = t.wirePlain()
	}
	c := check{read: map[string]any{"op": "values"}, test: map[string]any{"t": "texts", "e": wire, "normalize": false}}
	return a.run(newSpec("toHaveValues", "expected", listJSON(list)), c, func(es *engineSample) sample {
		v, _ := As[[]string](es.R, nil)
		// A one-element read carries no per-item matches; compare as shown.
		var m []bool
		for i := 0; i < len(v) && i < len(list); i++ {
			m = append(m, !list[i].regex && list[i].text == v[i])
		}
		return arrayOut(list, v, m, a.negated)
	})
}

// ToHaveAttribute asserts the attribute is present and, with value,
// equals it or matches the pattern.
func (a *LocatorAssertions) ToHaveAttribute(name string, value ...any) error {
	var want *TextMatch
	if len(value) > 0 {
		t, err := toTextMatch(value[0])
		if err != nil {
			return newError(KindUsage, "expect.toHaveAttribute: %v", err)
		}
		want = &t
	}
	var s spec
	switch {
	case want == nil:
		s = newSpec("toHaveAttribute", "expected", "have attribute")
	case want.regex:
		s = newSpec("toHaveAttribute", "expected", showText(*want)).labels("Expected pattern", "Received string")
	default:
		s = newSpec("toHaveAttribute", "expected", showText(*want))
	}
	test := map[string]any{"t": "attr", "normalize": false}
	if want != nil {
		test["e"] = want.wirePlain()
	}
	c := check{read: map[string]any{"op": "attr", "args": map[string]any{"name": name}}, test: test}
	return a.run(s, c, func(es *engineSample) sample {
		v, isStr := es.R.(string)
		var r string
		switch {
		case want == nil && isStr:
			r = "have attribute"
		case want == nil:
			r = "not have attribute"
		// null and "" print alike, so say that instead of a confusing "null".
		case !isStr && want.regex:
			r = `""`
		case !isStr && want.text == "":
			r = "serializes to the same string"
		case !isStr:
			r = "null"
		default:
			r = jsonString(v)
		}
		return sample{found: true, received: strp(r)}
	})
}

func attrString(es *engineSample) *string {
	s, _ := es.R.(string)
	return strp(jsonString(s))
}

// ToHaveClass asserts the class attribute equals expected
// (whitespace-normalized) or matches the pattern.
func (a *LocatorAssertions) ToHaveClass(expected any) error {
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveClass: %v", err)
	}
	s := newSpec("toHaveClass", "expected", showText(t))
	if t.regex {
		s = s.labels("Expected pattern", "Received string")
	}
	c := check{read: map[string]any{"op": "attr", "args": map[string]any{"name": "class"}}, test: map[string]any{"t": "text", "e": t.wirePlain()}}
	return a.run(s, c, func(es *engineSample) sample { return sample{found: true, received: attrString(es)} })
}

// ToContainClass asserts every class in expected is present.
func (a *LocatorAssertions) ToContainClass(expected string) error {
	s := newSpec("toContainClass", "expected", jsonString(expected)).labels("Expected", "Received")
	c := check{read: map[string]any{"op": "attr", "args": map[string]any{"name": "class"}}, test: map[string]any{"t": "classes", "e": expected}}
	return a.run(s, c, func(es *engineSample) sample { return sample{found: true, received: attrString(es)} })
}

// ToHaveId asserts the element's id.
func (a *LocatorAssertions) ToHaveId(expected any) error {
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveId: %v", err)
	}
	c := check{read: map[string]any{"op": "attr", "args": map[string]any{"name": "id"}}, test: map[string]any{"t": "text", "e": t.wirePlain(), "normalize": false}}
	return a.run(newSpec("toHaveId", "expected", showText(t)), c, func(es *engineSample) sample { return sample{found: true, received: attrString(es)} })
}

// ToHaveCSS asserts a computed style property equals value or matches the pattern.
func (a *LocatorAssertions) ToHaveCSS(name string, value any) error {
	t, err := toTextMatch(value)
	if err != nil {
		return newError(KindUsage, "expect.toHaveCSS: %v", err)
	}
	c := check{read: map[string]any{"op": "css", "args": map[string]any{"name": name}}, test: map[string]any{"t": "text", "e": t.wirePlain(), "normalize": false}}
	return a.run(newSpec("toHaveCSS", "expected", showText(t)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveJSProperty asserts a JavaScript property of the element deeply equals value.
func (a *LocatorAssertions) ToHaveJSProperty(name string, value any) error {
	n, err := normalize(value)
	if err != nil {
		return newError(KindUsage, "expect.toHaveJSProperty: %v", err)
	}
	c := check{read: map[string]any{"op": "prop", "args": map[string]any{"name": name}}, test: map[string]any{"t": "eq", "v": encodeArg(n), "ser": true}}
	return a.run(newSpec("toHaveJSProperty", "expected", show(n)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveRole asserts the element's ARIA role.
func (a *LocatorAssertions) ToHaveRole(role string) error {
	c := check{read: map[string]any{"op": "role"}, test: map[string]any{"t": "eq", "v": role}}
	return a.run(newSpec("toHaveRole", "expected", jsonString(role)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveAccessibleName asserts the element's accessible name.
func (a *LocatorAssertions) ToHaveAccessibleName(name any) error {
	t, err := toTextMatch(name)
	if err != nil {
		return newError(KindUsage, "expect.toHaveAccessibleName: %v", err)
	}
	c := check{read: map[string]any{"op": "name"}, test: map[string]any{"t": "text", "e": t.wirePlain()}}
	return a.run(newSpec("toHaveAccessibleName", "expected", showText(t)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveAccessibleDescription asserts the element's accessible description.
func (a *LocatorAssertions) ToHaveAccessibleDescription(description any) error {
	t, err := toTextMatch(description)
	if err != nil {
		return newError(KindUsage, "expect.toHaveAccessibleDescription: %v", err)
	}
	c := check{read: map[string]any{"op": "description"}, test: map[string]any{"t": "text", "e": t.wirePlain()}}
	return a.run(newSpec("toHaveAccessibleDescription", "expected", showText(t)), c, func(es *engineSample) sample {
		return sample{found: true, received: strp(show(es.R))}
	})
}

// ToHaveCount asserts the locator matches count elements.
func (a *LocatorAssertions) ToHaveCount(count int) error {
	c := check{read: map[string]any{"op": "count", "many": true}, test: map[string]any{"t": "count", "v": count}}
	return a.run(newSpec("toHaveCount", "expected", fmt.Sprint(count)), c, func(es *engineSample) sample {
		f, _ := es.R.(float64)
		n := uint64(f)
		return sample{found: true, received: strp(fmt.Sprint(n)), log: resolvedLog(n)}
	})
}

// PageAssertions are assertions on a page; see ExpectPage.
type PageAssertions struct {
	page    *Page
	negated bool
	timeout time.Duration
}

// Not is the opposite assertion.
func (a *PageAssertions) Not() *PageAssertions {
	c := *a
	c.negated = !c.negated
	return &c
}

// WithTimeout polls this long instead of the expect timeout.
func (a *PageAssertions) WithTimeout(timeout time.Duration) *PageAssertions {
	c := *a
	c.timeout = timeout
	return &c
}

func (a *PageAssertions) budget() time.Duration {
	if a.timeout > 0 {
		return a.timeout
	}
	return a.page.currentTimeouts().Expect
}

// poll polls expr (a page expression yielding [value, pass]) until it
// passes, or fails when negated. The test runs in the page, so a pattern
// is a JavaScript regular expression, as everywhere else.
func (a *PageAssertions) poll(s spec, expr string) error {
	backoff := []time.Duration{0, 20, 50, 100, 100, 250}
	budget := a.budget()
	deadline := time.Now().Add(budget)
	var last *string
	for attempt := 0; ; attempt++ {
		if v, err := a.page.Evaluate(expr); err == nil {
			if pair, ok := v.([]any); ok && len(pair) == 2 {
				pass, _ := pair[1].(bool)
				if pass != a.negated {
					return nil
				}
				str, _ := pair[0].(string)
				last = &str
			}
		}
		if !time.Now().Before(deadline) {
			break
		}
		time.Sleep(backoff[min(attempt, len(backoff)-1)] * time.Millisecond)
	}
	var smp *sample
	if last != nil {
		smp = &sample{found: true, received: strp(jsonString(*last))}
	}
	return &Error{Kind: KindAssertion, Message: render("page", "", s, a.negated, budget, smp, "", "")}
}

// ToHaveURL asserts the page URL equals expected (resolved against the
// base URL) or matches the pattern.
func (a *PageAssertions) ToHaveURL(expected any) error {
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveURL: %v", err)
	}
	if !t.regex {
		t = Text(a.page.resolveURL(t.text))
	}
	return a.poll(newSpec("toHaveURL", "expected", showText(t)), pageTest("location.href", t, false))
}

// ToHaveTitle asserts the document title equals expected
// (whitespace-normalized) or matches the pattern.
func (a *PageAssertions) ToHaveTitle(expected any) error {
	t, err := toTextMatch(expected)
	if err != nil {
		return newError(KindUsage, "expect.toHaveTitle: %v", err)
	}
	return a.poll(newSpec("toHaveTitle", "expected", showText(t)), pageTest("document.title", t, true))
}

// pageTest is a page expression yielding [value, matches] for valueExpr
// against want: whitespace-normalized when normalized, a pattern tested
// as a JavaScript regular expression.
func pageTest(valueExpr string, want TextMatch, normalized bool) string {
	norm := `(function(s){return String(s).replace(/[​­]/g,'').trim().replace(/\s+/g,' ');})`
	var test string
	switch {
	case want.regex:
		test = "new RegExp(" + jsonString(want.source) + ", " + jsonString(want.flags) + ").test(v)"
	case normalized:
		test = norm + "(v) === " + norm + "(" + jsonString(want.text) + ")"
	default:
		test = "v === " + jsonString(want.text)
	}
	return "(function(){var v=" + valueExpr + ";return [v, " + test + "];})()"
}
