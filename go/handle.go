package testsurfer

// JSHandle: a value that stays in the page, held by the test.

import "fmt"

// JSHandle is a page value held by the test (Playwright's JSHandle).
// Pass AsArg to an Evaluate to hand the value back in.
type JSHandle struct {
	page    *Page
	id      uint64
	preview string
}

func (h *JSHandle) String() string { return "JSHandle@" + h.preview }

// adoptHandle is the handle the expression's value (awaited) gets.
func adoptHandle(p *Page, expr string) (*JSHandle, error) {
	v, err := p.engineCall("E.adoptValue("+expr+")", "")
	if err != nil {
		return nil, err
	}
	m, _ := v.(map[string]any)
	id, ok := m["id"].(float64)
	if !ok {
		return nil, newError(KindUsage, "evaluateHandle: the page sent no handle")
	}
	preview, _ := m["p"].(string)
	return &JSHandle{page: p, id: uint64(id), preview: preview}, nil
}

func (h *JSHandle) call(function, encodedArg string) string {
	return fmt.Sprintf("(%s)(E.h(%d),E.des(%s))", function, h.id, encodedArg)
}

// Evaluate calls function(value, arg) in the page and returns its result.
func (h *JSHandle) Evaluate(function string, arg ...any) (any, error) {
	a, err := encodedArg("jsHandle.evaluate", arg)
	if err != nil {
		return nil, err
	}
	return h.page.engineCall(h.call(function, a), "")
}

// EvaluateHandle is like Evaluate, keeping the result in the page.
func (h *JSHandle) EvaluateHandle(function string, arg ...any) (*JSHandle, error) {
	a, err := encodedArg("jsHandle.evaluateHandle", arg)
	if err != nil {
		return nil, err
	}
	return adoptHandle(h.page, h.call(function, a))
}

// JSONValue is the value, serialized back.
func (h *JSHandle) JSONValue() (any, error) {
	return h.page.engineCall(fmt.Sprintf("E.h(%d)", h.id), "")
}

// GetProperty is a handle to one property of the value.
func (h *JSHandle) GetProperty(name string) (*JSHandle, error) {
	return adoptHandle(h.page, fmt.Sprintf("(function(v){return v==null?undefined:v[%s];})(E.h(%d))", jsString(name), h.id))
}

// AsArg is this value as an Evaluate argument: the page gets the value itself.
func (h *JSHandle) AsArg() map[string]any { return map[string]any{handleKey: h.id} }

// Dispose lets the page forget the value.
func (h *JSHandle) Dispose() error {
	_, _ = h.page.engineCall(fmt.Sprintf("E.drop(%d)", h.id), "")
	return nil
}

// EvaluateHandle is like Evaluate, but keeps the result in the page and returns a handle to it.
func (p *Page) EvaluateHandle(expression string, arg ...any) (*JSHandle, error) {
	a, err := encodedArg("page.evaluateHandle", arg)
	if err != nil {
		return nil, err
	}
	return adoptHandle(p, evalBody(expression, a))
}
