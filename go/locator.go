package testsurfer

// Locators: lazy, re-resolving element queries.
//
// A locator holds a chain of queries, never an element. Each action and
// read resolves the chain again in the page, so locators survive
// re-renders and navigations. One-element operations are strict: more
// than one match fails unless First, Last or Nth picks one. Actions
// wait, in the daemon, until the element is attached, visible, enabled
// and not covered, then act with trusted native input.

import (
	"encoding/base64"
	"fmt"
	"math"
	"os"
	"path/filepath"
	"runtime"
	"strings"
	"time"
)

// BoundingBox is a rectangle in CSS pixels, relative to the main frame's viewport.
type BoundingBox struct {
	X      float64 `json:"x"`
	Y      float64 `json:"y"`
	Width  float64 `json:"width"`
	Height float64 `json:"height"`
}

// MouseButton is a mouse button.
type MouseButton int

const (
	MouseLeft MouseButton = iota
	MouseRight
	MouseMiddle
)

// Position is a point relative to an element's top left corner.
type Position struct {
	X float64
	Y float64
}

// ClickOptions are the options of Click.
type ClickOptions struct {
	Button MouseButton
	// ClickCount is 2 for a double click.
	ClickCount int
	// Modifiers: Shift, Control, Alt, Meta, or ControlOrMeta.
	Modifiers []string
	// Position is where to click, relative to the element's top left corner.
	Position *Position
	// Force skips the actionability checks.
	Force bool
	// Trial waits for the element and stops before clicking.
	Trial   bool
	Timeout time.Duration
}

// Locator is a set of elements a chain of queries finds. Locators are
// values: every method that narrows one returns a new one.
type Locator struct {
	page        *Page
	chain       chain
	description string
}

func newLocator(p *Page, c chain) *Locator { return &Locator{page: p, chain: c} }

// String is the locator in Playwright's notation, as error messages print it.
func (l *Locator) String() string {
	if l.description != "" {
		return l.description
	}
	return l.chain.describe()
}

func modifierWire(m string) string {
	switch m {
	case "ControlOrMeta":
		if runtime.GOOS == "darwin" {
			return "meta"
		}
		return "ctrl"
	case "Control":
		return "ctrl"
	}
	return strings.ToLower(m)
}

// Page is the page this locator belongs to.
func (l *Locator) Page() *Page { return l.page }

func (l *Locator) with(c chain) *Locator { return newLocator(l.page, c) }

func (l *Locator) timeout(t time.Duration) time.Duration {
	if t > 0 {
		return t
	}
	return l.page.currentTimeouts().Action
}

// Describe returns the same locator, printed as description in messages.
func (l *Locator) Describe(description string) *Locator {
	return &Locator{page: l.page, chain: l.chain, description: description}
}

// --- narrowing ---------------------------------------------------------

// First is the first match.
func (l *Locator) First() *Locator { return l.Nth(0) }

// Last is the last match.
func (l *Locator) Last() *Locator { return l.Nth(-1) }

// Nth is the match at index; negative counts from the end.
func (l *Locator) Nth(index int) *Locator {
	return l.with(l.chain.withLast(func(s *step) { i := index; s.index = &i }))
}

// Filter keeps only the matches that pass filter.
func (l *Locator) Filter(f Filter) *Locator {
	inner := filter{visible: f.Visible}
	var bad error
	read := func(v any) *TextMatch {
		if v == nil {
			return nil
		}
		t, err := toTextMatch(v)
		if err != nil {
			bad = err
			return nil
		}
		return &t
	}
	inner.hasText = read(f.HasText)
	inner.hasNotText = read(f.HasNotText)
	if f.Has != nil {
		inner.has = f.Has.chain
	}
	if f.HasNot != nil {
		inner.hasNot = f.HasNot.chain
	}
	if bad != nil {
		return l.with(chain{stepOf(invalidQuery(l.String()+".filter()", bad.Error()))})
	}
	return l.with(l.chain.withLast(func(s *step) { s.filters = append(s.filters, inner) }))
}

// And matches elements both this and other match.
func (l *Locator) And(other *Locator) *Locator {
	return l.with(chain{stepOf(&query{kind: qAnd, left: l.chain, right: other.chain})})
}

// Or matches elements this or other matches.
func (l *Locator) Or(other *Locator) *Locator {
	return l.with(chain{stepOf(&query{kind: qOr, left: l.chain, right: other.chain})})
}

// Locator finds elements inside this one's matches by selector.
func (l *Locator) Locator(selector string) *Locator {
	return l.with(l.chain.thenAll(selectorSteps(selector)))
}

// LocatorIn finds elements inside this one's matches that inner finds.
func (l *Locator) LocatorIn(inner *Locator) *Locator { return l.with(l.chain.thenAll(inner.chain)) }

// ContentFrame is the document of the iframe this locator matches.
func (l *Locator) ContentFrame() *Locator { return l.with(l.chain.then(stepOf(&query{kind: qFrame}))) }

// GetByRole finds elements inside this one's matches by ARIA role.
func (l *Locator) GetByRole(role string, options ...ByRole) *Locator {
	return l.with(l.chain.then(stepOf(roleQuery(role, firstOr(options)))))
}

// GetByText finds elements inside this one's matches by text.
func (l *Locator) GetByText(text any, options ...TextOptions) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qText, "", "", text, firstOr(options).Exact))))
}

// GetByLabel finds form controls inside this one's matches by label.
func (l *Locator) GetByLabel(text any, options ...TextOptions) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qLabel, "", "", text, firstOr(options).Exact))))
}

// GetByPlaceholder finds inputs inside this one's matches by placeholder.
func (l *Locator) GetByPlaceholder(text any, options ...TextOptions) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qAttr, "getByPlaceholder", "placeholder", text, firstOr(options).Exact))))
}

// GetByAltText finds elements inside this one's matches by alt text.
func (l *Locator) GetByAltText(text any, options ...TextOptions) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qAttr, "getByAltText", "alt", text, firstOr(options).Exact))))
}

// GetByTitle finds elements inside this one's matches by title.
func (l *Locator) GetByTitle(text any, options ...TextOptions) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qAttr, "getByTitle", "title", text, firstOr(options).Exact))))
}

// GetByTestId finds elements inside this one's matches by test id.
func (l *Locator) GetByTestId(id any) *Locator {
	return l.with(l.chain.then(stepOf(textQuery(qAttr, "getByTestId", l.page.testIDAttribute(), id, true))))
}

// --- engine calls ------------------------------------------------------

func (l *Locator) steps() ([]any, error) {
	s, err := l.chain.wireChecked()
	if err != nil {
		return nil, &Error{Kind: KindPage, Message: err.Error()}
	}
	return s, nil
}

func (l *Locator) request(op string, args any) (*locateRequest, error) {
	s, err := l.steps()
	if err != nil {
		return nil, err
	}
	return &locateRequest{steps: s, op: op, args: args}, nil
}

func (l *Locator) strictError(api string, r *locateReply) *Error {
	list := make([]string, len(r.Strict))
	for i, p := range r.Strict {
		list[i] = fmt.Sprintf("    %d) %s", i+1, p)
	}
	var n uint64
	if r.N != nil {
		n = *r.N
	}
	return &Error{Kind: KindStrictMode, Message: fmt.Sprintf("%s: Error: strict mode violation: %s resolved to %d elements:\n%s\n", api, l, n, strings.Join(list, "\n"))}
}

// settled is the value of a waited-on reply, or the error Playwright gives for it.
func (l *Locator) settled(api string, budget time.Duration, r *locateReply) (any, error) {
	if r.is("strict") {
		return nil, l.strictError(api, r)
	}
	if r.is("ok") {
		return r.V, nil
	}
	why := ""
	if r.Why != nil {
		why = "\n  - " + *r.Why
	}
	return nil, newError(KindTimeout, "%s: Timeout %dms exceeded.\nCall log:\n  - waiting for %s%s", api, budget.Milliseconds(), l, why)
}

// waitOne waits for one element and runs op on it, as the daemon judges it ready.
func (l *Locator) waitOne(api, op string, args any, timeout time.Duration, fn string) (any, error) {
	budget := l.timeout(timeout)
	req, err := l.request(op, args)
	if err != nil {
		return nil, err
	}
	r, err := l.page.locateWaiting(req, budget, fn, nil)
	if err != nil {
		return nil, err
	}
	return l.settled(api, budget, r)
}

// peek runs a one-element op without waiting; ok is false when nothing matches.
func (l *Locator) peek(api, op string, args any) (any, bool, error) {
	req, err := l.request(op, args)
	if err != nil {
		return nil, false, err
	}
	r, err := l.page.locate(req, &locateOptions{})
	if err != nil {
		return nil, false, err
	}
	if r.is("strict") {
		return nil, false, l.strictError(api, r)
	}
	if r.is("none") {
		return nil, false, nil
	}
	return r.V, true, nil
}

// many runs an op over all current matches.
func (l *Locator) many(op string, args any, fn string) (any, error) {
	req, err := l.request(op, args)
	if err != nil {
		return nil, err
	}
	req.many = true
	r, err := l.page.locate(req, &locateOptions{fn: fn})
	if err != nil {
		return nil, err
	}
	return r.V, nil
}

// --- actions -----------------------------------------------------------

// Click clicks the element with trusted native input: vibesurfer waits
// for it, clicks, lets focus settle, and clicks again if a re-render
// swallowed the click.
func (l *Locator) Click(options ...ClickOptions) error {
	o := firstOr(options)
	var pos any
	if o.Position != nil {
		pos = map[string]any{"x": o.Position.X, "y": o.Position.Y}
	}
	point := map[string]any{"position": pos, "force": o.Force}
	budget := l.timeout(o.Timeout)
	if o.Trial {
		_, err := l.waitOne("locator.click", "clickPoint", point, o.Timeout, "")
		return err
	}
	click := map[string]any{"mode": l.page.inputMode.String()}
	switch o.Button {
	case MouseRight:
		click["button"] = "right"
	case MouseMiddle:
		click["button"] = "middle"
	}
	if o.ClickCount > 1 {
		click["count"] = min(o.ClickCount, 3)
	}
	if len(o.Modifiers) > 0 {
		mods := make([]string, len(o.Modifiers))
		for i, m := range o.Modifiers {
			mods[i] = modifierWire(m)
		}
		click["modifiers"] = strings.Join(mods, ",")
	}
	req, err := l.request("clickPoint", point)
	if err != nil {
		return err
	}
	r, err := l.page.locateWaiting(req, budget, "", click)
	if err != nil {
		// A popup's own Close button: the click closed the page under it.
		if l.page.closedByItself(err) {
			return nil
		}
		return err
	}
	_, err = l.settled("locator.click", budget, r)
	return err
}

// Dblclick double-clicks the element.
func (l *Locator) Dblclick(options ...ClickOptions) error {
	o := firstOr(options)
	o.ClickCount = 2
	return l.Click(o)
}

// Hover moves the pointer over the element with trusted input.
func (l *Locator) Hover() error {
	pt, err := l.waitOne("locator.hover", "clickPoint", map[string]any{"enabled": false}, 0, "")
	if err != nil {
		return err
	}
	m, _ := pt.(map[string]any)
	x, _ := m["x"].(float64)
	y, _ := m["y"].(float64)
	return l.page.mouseMove(x, y)
}

// Fill replaces the field's value (inputs, textareas, contenteditable).
func (l *Locator) Fill(value string) error {
	_, err := l.waitOne("locator.fill", "fill", map[string]any{"value": value}, 0, "")
	return err
}

// Clear empties the field.
func (l *Locator) Clear() error { return l.Fill("") }

// PressSequentially focuses the element, then types with trusted
// per-character key events, for editors that ignore Fill.
func (l *Locator) PressSequentially(text string) error {
	if _, err := l.waitOne("locator.pressSequentially", "focus", map[string]any{}, 0, ""); err != nil {
		return err
	}
	return l.page.typeTrusted(text)
}

// Press focuses the element and presses a key or chord: Enter, Control+A.
func (l *Locator) Press(key string) error {
	_, err := l.waitOne("locator.press", "press", map[string]any{"key": key}, 0, "")
	return err
}

// Focus focuses the element.
func (l *Locator) Focus() error {
	_, err := l.waitOne("locator.focus", "focus", map[string]any{}, 0, "")
	return err
}

// Blur removes focus from the element.
func (l *Locator) Blur() error {
	_, err := l.waitOne("locator.blur", "blur", map[string]any{}, 0, "")
	return err
}

// SetChecked checks or unchecks a checkbox or radio by clicking it.
func (l *Locator) SetChecked(checked bool) error {
	state, err := l.waitOne("locator.setChecked", "checked", map[string]any{}, 0, "")
	if err != nil {
		return err
	}
	if b, ok := state.(bool); ok && b == checked {
		return nil
	}
	if err := l.Click(); err != nil {
		return err
	}
	// The click's events may still be on their way to the page
	// (WebKitGTK sends each once the last is acknowledged), so give the
	// state a moment to change before calling the click a failure.
	deadline := time.Now().Add(time.Second)
	for {
		v, found, err := l.peek("locator.setChecked", "checked", map[string]any{})
		if err != nil {
			return err
		}
		if !found {
			return nil
		}
		if b, ok := v.(bool); ok && b == checked {
			return nil
		}
		if !time.Now().Before(deadline) {
			return newError(KindPage, "Clicking the checkbox did not change its state")
		}
		time.Sleep(10 * time.Millisecond)
	}
}

// Check checks a checkbox or radio.
func (l *Locator) Check() error { return l.SetChecked(true) }

// Uncheck unchecks a checkbox.
func (l *Locator) Uncheck() error { return l.SetChecked(false) }

// SelectOption is one option for Locator.SelectOption: by value or
// label (a plain string), by value, by label, or by index.
type SelectOption struct {
	Value *string
	Label *string
	Index *int
	// ValueOrLabel matches an option whose value or label is this.
	ValueOrLabel *string
}

func (o SelectOption) wire() map[string]any {
	switch {
	case o.Value != nil:
		return map[string]any{"value": *o.Value}
	case o.Label != nil:
		return map[string]any{"label": *o.Label}
	case o.Index != nil:
		return map[string]any{"index": *o.Index}
	case o.ValueOrLabel != nil:
		return map[string]any{"valueOrLabel": *o.ValueOrLabel}
	}
	return map[string]any{"valueOrLabel": ""}
}

// SelectOption selects options: each a string (value or label) or a
// SelectOption. It returns the selected values. None deselects all.
func (l *Locator) SelectOption(options ...any) ([]string, error) {
	wanted := make([]any, 0, len(options))
	for _, o := range options {
		switch x := o.(type) {
		case string:
			s := x
			wanted = append(wanted, SelectOption{ValueOrLabel: &s}.wire())
		case SelectOption:
			wanted = append(wanted, x.wire())
		case []string:
			for _, s := range x {
				s := s
				wanted = append(wanted, SelectOption{ValueOrLabel: &s}.wire())
			}
		default:
			return nil, newError(KindUsage, "locator.selectOption: an option must be a string or a SelectOption, not %T", o)
		}
	}
	r, err := l.waitOne("locator.selectOption", "selectOption", map[string]any{"values": wanted}, 0, "")
	if err != nil {
		return nil, err
	}
	m, _ := r.(map[string]any)
	out, _ := As[[]string](m["values"], nil)
	return out, nil
}

// InputFile is a file for SetInputFiles: a path on disk, or a buffer
// with a name and MIME type.
type InputFile struct {
	Path     string
	Name     string
	MimeType string
	Buffer   []byte
}

// FilePath is an InputFile on disk.
func FilePath(path string) InputFile { return InputFile{Path: path} }

// read returns the file's name, MIME type and bytes.
func (f InputFile) read(api string) (string, string, []byte, error) {
	if f.Path == "" {
		return f.Name, f.MimeType, f.Buffer, nil
	}
	data, err := os.ReadFile(f.Path)
	if err != nil {
		return "", "", nil, newError(KindUsage, "%s: %s: %v", api, f.Path, err)
	}
	return filepath.Base(f.Path), mimeOf(f.Path), data, nil
}

// SetInputFiles sets the files of an <input type=file>.
func (l *Locator) SetInputFiles(files ...InputFile) error {
	payload := make([]any, 0, len(files))
	for _, f := range files {
		name, mime, data, err := f.read("locator.setInputFiles")
		if err != nil {
			return err
		}
		payload = append(payload, map[string]any{"name": name, "mimeType": mime, "b64": base64.StdEncoding.EncodeToString(data)})
	}
	_, err := l.waitOne("locator.setInputFiles", "setFiles", map[string]any{"files": payload}, 0, "")
	return err
}

// SelectText selects the element's text (inputs and contenteditable).
func (l *Locator) SelectText() error {
	_, err := l.waitOne("locator.selectText", "selectText", map[string]any{}, 0, "")
	return err
}

// DispatchEvent fires a DOM event on the element, e.g. click or input.
func (l *Locator) DispatchEvent(kind string, init ...any) error {
	var i any
	if len(init) > 0 {
		i = init[0]
	}
	_, err := l.waitOne("locator.dispatchEvent", "dispatch", map[string]any{"type": kind, "init": i}, 0, "")
	return err
}

// ScrollIntoViewIfNeeded scrolls the element into view.
func (l *Locator) ScrollIntoViewIfNeeded() error {
	_, err := l.waitOne("locator.scrollIntoViewIfNeeded", "scroll", map[string]any{}, 0, "")
	return err
}

// DragTo drags this element onto target with trusted pointer input.
func (l *Locator) DragTo(target *Locator) error {
	from, err := l.BoundingBox()
	if err != nil {
		return err
	}
	if from == nil {
		return newError(KindTimeout, "locator.dragTo: %s is not rendered", l)
	}
	to, err := target.BoundingBox()
	if err != nil {
		return err
	}
	if to == nil {
		return newError(KindTimeout, "locator.dragTo: %s is not rendered", target)
	}
	return l.page.mouseDrag(from.X+from.Width/2, from.Y+from.Height/2, to.X+to.Width/2, to.Y+to.Height/2)
}

// WaitForOptions are the options of Locator.WaitFor.
type WaitForOptions struct {
	// State is attached, detached, visible (default) or hidden.
	State   string
	Timeout time.Duration
}

// WaitFor waits until the matches are attached, detached, visible (default) or hidden.
func (l *Locator) WaitFor(options ...WaitForOptions) error {
	o := firstOr(options)
	state := o.State
	if state == "" {
		state = "visible"
	}
	budget := l.timeout(o.Timeout)
	req, err := l.request("waitState", map[string]any{"state": state})
	if err != nil {
		return err
	}
	req.many = true
	r, err := l.page.locateWaiting(req, budget, "", nil)
	if err != nil {
		return err
	}
	if r.is("strict") {
		return l.strictError("locator.waitFor", r)
	}
	if r.is("ok") {
		return nil
	}
	return newError(KindTimeout, "locator.waitFor: Timeout %dms exceeded.\nCall log:\n  - waiting for %s to be %s", budget.Milliseconds(), l, state)
}

// --- reading -----------------------------------------------------------

func readAs[T any](l *Locator, api, op string, args any) (T, error) {
	v, err := l.waitOne(api, op, args, 0, "")
	if err != nil {
		var zero T
		return zero, err
	}
	out, err := As[T](v, nil)
	if err != nil {
		return out, newError(KindDaemon, "%s: unexpected value: %v", api, err)
	}
	return out, nil
}

// TextContent is the element's textContent.
func (l *Locator) TextContent() (string, error) {
	return readAs[string](l, "locator.textContent", "text", map[string]any{})
}

// InnerText is the element's innerText.
func (l *Locator) InnerText() (string, error) {
	return readAs[string](l, "locator.innerText", "innerText", map[string]any{})
}

// InnerHTML is the element's innerHTML.
func (l *Locator) InnerHTML() (string, error) {
	return readAs[string](l, "locator.innerHTML", "innerHTML", map[string]any{})
}

// GetAttribute is the attribute's value; ok is false when the element has none.
func (l *Locator) GetAttribute(name string) (value string, ok bool, err error) {
	v, err := readAs[*string](l, "locator.getAttribute", "attr", map[string]any{"name": name})
	if err != nil || v == nil {
		return "", false, err
	}
	return *v, true, nil
}

// InputValue is the field's value.
func (l *Locator) InputValue() (string, error) {
	return readAs[string](l, "locator.inputValue", "value", map[string]any{})
}

// IsChecked reports whether a checkbox or radio is checked.
func (l *Locator) IsChecked() (bool, error) {
	return readAs[bool](l, "locator.isChecked", "checked", map[string]any{})
}

// IsDisabled reports whether the element is disabled.
func (l *Locator) IsDisabled() (bool, error) {
	return readAs[bool](l, "locator.isDisabled", "disabled", map[string]any{})
}

// IsEnabled reports whether the element is enabled.
func (l *Locator) IsEnabled() (bool, error) {
	d, err := l.IsDisabled()
	return !d, err
}

// IsEditable reports whether the element is editable.
func (l *Locator) IsEditable() (bool, error) {
	return readAs[bool](l, "locator.isEditable", "editable", map[string]any{})
}

// IsFocused reports whether the element has focus.
func (l *Locator) IsFocused() (bool, error) {
	return readAs[bool](l, "locator.isFocused", "focused", map[string]any{})
}

// IsVisible reports whether the element is visible right now (no waiting).
func (l *Locator) IsVisible() (bool, error) {
	v, found, err := l.peek("locator.isVisible", "visible", map[string]any{})
	if err != nil || !found {
		return false, err
	}
	b, _ := v.(bool)
	return b, nil
}

// IsHidden reports whether the element is hidden right now.
func (l *Locator) IsHidden() (bool, error) {
	v, err := l.IsVisible()
	return !v, err
}

// Count is the number of current matches (no waiting).
func (l *Locator) Count() (int, error) {
	req, err := l.request("count", map[string]any{})
	if err != nil {
		return 0, err
	}
	req.many = true
	r, err := l.page.locate(req, &locateOptions{})
	if err != nil {
		// A navigation under the query: nothing matched in that document.
		if IsKind(err, KindContextDestroyed) {
			return 0, nil
		}
		return 0, err
	}
	if r.N == nil {
		return 0, nil
	}
	return int(*r.N), nil
}

// All is one locator per current match, in document order (no waiting).
func (l *Locator) All() ([]*Locator, error) {
	n, err := l.Count()
	if err != nil {
		return nil, err
	}
	out := make([]*Locator, n)
	for i := range out {
		out[i] = l.Nth(i)
	}
	return out, nil
}

// AllTextContents are the textContents of all matches.
func (l *Locator) AllTextContents() ([]string, error) {
	v, err := l.many("texts", map[string]any{}, "")
	if err != nil {
		return nil, err
	}
	out, _ := As[[]string](v, nil)
	return out, nil
}

// AllInnerTexts are the innerTexts of all matches.
func (l *Locator) AllInnerTexts() ([]string, error) {
	v, err := l.many("innerTexts", map[string]any{}, "")
	if err != nil {
		return nil, err
	}
	out, _ := As[[]string](v, nil)
	return out, nil
}

// BoundingBox is the element's box, or nil when it is not rendered.
func (l *Locator) BoundingBox() (*BoundingBox, error) {
	return readAs[*BoundingBox](l, "locator.boundingBox", "box", map[string]any{})
}

// Evaluate calls function(element, arg) in the page and returns its result.
func (l *Locator) Evaluate(function string, arg ...any) (any, error) {
	a, err := normalizedArg("locator.evaluate", arg)
	if err != nil {
		return nil, err
	}
	return l.waitOne("locator.evaluate", "eval", map[string]any{"arg": a}, 0, function)
}

// EvaluateAll calls function(elements, arg) with every match and returns its result.
func (l *Locator) EvaluateAll(function string, arg ...any) (any, error) {
	a, err := normalizedArg("locator.evaluateAll", arg)
	if err != nil {
		return nil, err
	}
	return l.many("evalAll", map[string]any{"arg": a}, function)
}

// normalizedArg is an evaluate argument in the engine's tagged form.
func normalizedArg(api string, arg []any) (any, error) {
	var a any
	if len(arg) > 0 {
		a = arg[0]
	}
	n, err := normalize(a)
	if err != nil {
		return nil, newError(KindUsage, "%s: argument is not serializable: %v", api, err)
	}
	return encodeArg(n), nil
}

// EvalOnSelector calls function(element, arg) on the first element
// matching selector, without waiting and without strict mode
// (Playwright's page.$eval); an error when nothing matches.
func (p *Page) EvalOnSelector(selector, function string, arg ...any) (any, error) {
	a, err := normalizedArg("page.$eval", arg)
	if err != nil {
		return nil, err
	}
	req, err := p.Locator(selector).request("eval", map[string]any{"arg": a})
	if err != nil {
		return nil, err
	}
	req.first = true
	r, err := p.locate(req, &locateOptions{fn: function})
	if err != nil {
		return nil, err
	}
	if r.is("none") {
		return nil, newError(KindUsage, "page.$eval: Failed to find element matching selector \"%s\"", selector)
	}
	return r.V, nil
}

// EvalOnSelectorAll calls function(elements, arg) with every element
// matching selector (Playwright's page.$$eval).
func (p *Page) EvalOnSelectorAll(selector, function string, arg ...any) (any, error) {
	return p.Locator(selector).EvaluateAll(function, arg...)
}

// locateWaiting sends a locator request the daemon waits on until the
// element is ready, more than one matches, or timeout runs out.
func (p *Page) locateWaiting(req *locateRequest, timeout time.Duration, fn string, click map[string]any) (*locateReply, error) {
	r, err := p.locate(req, &locateOptions{fn: fn, wait: true, timeout: timeout, click: click})
	if err != nil {
		return nil, err
	}
	if r.Clicks != nil && r.token != "" {
		p.setToken(r.token)
	}
	return r, nil
}

// mouseMove moves the pointer to (x, y) in CSS pixels with trusted input.
func (p *Page) mouseMove(x, y float64) error {
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_move_to", id, fmtCoord(x), fmtCoord(y)).flag("css").
		flagValue("session", p.sessionID).flagValue("mode", p.inputMode.String())
	_, err = p.wire.call(req)
	return err
}

// mouseDrag presses at (x1, y1), moves along a path, and releases at (x2, y2).
func (p *Page) mouseDrag(x1, y1, x2, y2 float64) error {
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_drag", id, fmtCoord(x1), fmtCoord(y1), fmtCoord(x2), fmtCoord(y2)).flag("css").
		flagValue("session", p.sessionID).flagValue("token", p.currentToken()).flagValue("mode", p.inputMode.String())
	resp, err := p.wire.call(req)
	if err != nil {
		return err
	}
	p.setToken(resp.token)
	return nil
}

// typeTrusted types text into the focused element with trusted key events.
func (p *Page) typeTrusted(text string) error {
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_type", id, text).flagValue("session", p.sessionID).flagValue("mode", p.inputMode.String())
	_, err = p.wire.call(req)
	return err
}

// mimeOf guesses a MIME type by file extension, as Playwright does for a path.
func mimeOf(p string) string {
	switch strings.ToLower(strings.TrimPrefix(filepath.Ext(p), ".")) {
	case "txt":
		return "text/plain"
	case "html", "htm":
		return "text/html"
	case "css":
		return "text/css"
	case "js":
		return "text/javascript"
	case "json":
		return "application/json"
	case "png":
		return "image/png"
	case "jpg", "jpeg":
		return "image/jpeg"
	case "gif":
		return "image/gif"
	case "svg":
		return "image/svg+xml"
	case "pdf":
		return "application/pdf"
	case "webp":
		return "image/webp"
	case "csv":
		return "text/csv"
	case "zip":
		return "application/zip"
	}
	return "application/octet-stream"
}

// fmtCoord rounds to two decimals and prints as Rust's f64 Display does.
func fmtCoord(v float64) string { return fmtNum(math.Round(v*100) / 100) }
