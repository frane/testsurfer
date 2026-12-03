package testsurfer

// Frames: FrameLocator for locators inside an iframe, and Frame for the
// page's frame tree.

import "fmt"

// FrameLocator finds locators inside the document of the iframe its
// owner locator matches (Playwright's FrameLocator).
type FrameLocator struct {
	frame *Locator
}

// Owner is the <iframe> locator itself.
func (f *FrameLocator) Owner() *Locator { return f.frame }

func (f *FrameLocator) inside() *Locator { return f.frame.ContentFrame() }

func (f *FrameLocator) First() *FrameLocator        { return &FrameLocator{f.frame.First()} }
func (f *FrameLocator) Last() *FrameLocator         { return &FrameLocator{f.frame.Last()} }
func (f *FrameLocator) Nth(index int) *FrameLocator { return &FrameLocator{f.frame.Nth(index)} }

// Locator finds elements in the frame by selector.
func (f *FrameLocator) Locator(selector string) *Locator { return f.inside().Locator(selector) }

// FrameLocator is an iframe inside this one.
func (f *FrameLocator) FrameLocator(selector string) *FrameLocator {
	return &FrameLocator{f.inside().Locator(selector)}
}

func (f *FrameLocator) GetByRole(role string, options ...ByRole) *Locator {
	return f.inside().GetByRole(role, options...)
}

func (f *FrameLocator) GetByText(text any, options ...TextOptions) *Locator {
	return f.inside().GetByText(text, options...)
}

func (f *FrameLocator) GetByLabel(text any, options ...TextOptions) *Locator {
	return f.inside().GetByLabel(text, options...)
}

func (f *FrameLocator) GetByPlaceholder(text any, options ...TextOptions) *Locator {
	return f.inside().GetByPlaceholder(text, options...)
}

func (f *FrameLocator) GetByAltText(text any, options ...TextOptions) *Locator {
	return f.inside().GetByAltText(text, options...)
}

func (f *FrameLocator) GetByTitle(text any, options ...TextOptions) *Locator {
	return f.inside().GetByTitle(text, options...)
}

func (f *FrameLocator) GetByTestId(id any) *Locator { return f.inside().GetByTestId(id) }

// Frame is one frame of a page: the main frame or an iframe.
type Frame struct {
	page *Page
	// element is the iframe element's handle; 0 for the main frame.
	element     uint64
	parent      uint64
	name        string
	url         string
	crossOrigin bool
}

func (f *Frame) String() string { return "Frame(" + f.url + ")" }
func (f *Frame) URL() string    { return f.url }
func (f *Frame) Name() string   { return f.name }
func (f *Frame) IsMain() bool   { return f.element == 0 }

// Locator finds elements in this frame by selector.
func (f *Frame) Locator(selector string) *Locator {
	if f.element == 0 {
		return f.page.Locator(selector)
	}
	return newLocator(f.page, chain{stepOf(&query{kind: qHandle, handle: f.element}), stepOf(&query{kind: qFrame})}).Locator(selector)
}

// Evaluate runs expression (or a function source called with arg) in this frame.
func (f *Frame) Evaluate(expression string, arg ...any) (any, error) {
	if f.element == 0 {
		return f.page.Evaluate(expression, arg...)
	}
	a, err := encodedArg("frame.evaluate", arg)
	if err != nil {
		return nil, err
	}
	if f.crossOrigin {
		return f.page.engineCall(evalBody(expression, a), f.url)
	}
	body := fmt.Sprintf("(function(){var w=E.h(%d).contentWindow;var v=w.eval(%s);return typeof v==='function'?v(E.des(%s)):v;})()",
		f.element, jsString("("+expression+")"), a)
	return f.page.engineCall(body, "")
}

// ParentIn is the frame this one sits in, found in a frame listing; nil for the main frame.
func (f *Frame) ParentIn(frames []*Frame) *Frame {
	if f.element == 0 {
		return nil
	}
	for _, x := range frames {
		if (f.parent == 0 && x.IsMain()) || (f.parent != 0 && x.element == f.parent) {
			return x
		}
	}
	return nil
}

// FrameLocator finds locators inside the iframe selector matches.
func (p *Page) FrameLocator(selector string) *FrameLocator { return &FrameLocator{p.Locator(selector)} }

// Frames are the main frame and every iframe, depth first.
func (p *Page) Frames() ([]*Frame, error) {
	out := []*Frame{p.MainFrame()}
	rows, err := p.engineCall("E.frames()", "")
	if err != nil {
		return nil, err
	}
	list, _ := rows.([]any)
	for _, row := range list {
		r, _ := row.([]any)
		if len(r) < 5 {
			continue
		}
		id, ok := r[0].(float64)
		if !ok {
			continue
		}
		fr := &Frame{page: p, element: uint64(id)}
		if parent, ok := r[1].(float64); ok {
			fr.parent = uint64(parent)
		}
		fr.name, _ = r[2].(string)
		fr.url, _ = r[3].(string)
		co, _ := r[4].(float64)
		fr.crossOrigin = co == 1
		out = append(out, fr)
	}
	return out, nil
}

// MainFrame is the main frame.
func (p *Page) MainFrame() *Frame { return &Frame{page: p, url: p.URL()} }

// WaitForLoadState waits until the page has loaded. Goto already waits;
// this is for a page that navigated by itself.
func (p *Page) WaitForLoadState() error {
	return p.WaitForFunction("document.readyState === 'complete'", p.currentTimeouts().Navigation)
}

// FrameLocator finds locators inside the iframe selector matches within this locator.
func (l *Locator) FrameLocator(selector string) *FrameLocator {
	return &FrameLocator{l.Locator(selector)}
}
