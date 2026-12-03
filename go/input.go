package testsurfer

// Keyboard and mouse at page level, as Playwright's page.keyboard and
// page.mouse. Pointer input is native and trusted (vibesurfer's cursor
// primitives); keys go to the focused element.

import "strconv"

// Keyboard is the keyboard of a page.
type Keyboard struct{ page *Page }

// Press presses a key or chord on the focused element: Enter, Shift+Tab, ControlOrMeta+a.
func (k *Keyboard) Press(key string) error {
	_, err := k.page.engineCall("E.key("+jsString(key)+")", "")
	return err
}

// Down holds a key down.
func (k *Keyboard) Down(key string) error {
	_, err := k.page.engineCall("E.key("+jsString(key)+",'down')", "")
	return err
}

// Up releases a key.
func (k *Keyboard) Up(key string) error {
	_, err := k.page.engineCall("E.key("+jsString(key)+",'up')", "")
	return err
}

// Type types text with trusted per-character key events.
func (k *Keyboard) Type(text string) error { return k.page.typeTrusted(text) }

// InsertText inserts text as an input event, without key events.
func (k *Keyboard) InsertText(text string) error {
	_, err := k.page.engineCall("E.insertText("+jsString(text)+")", "")
	return err
}

// pointerState is where the pointer is, and where it was pressed.
type pointerState struct {
	x, y    float64
	pressed bool
	pressX  float64
	pressY  float64
}

// Mouse is the mouse of a page. Coordinates are CSS pixels in the viewport.
type Mouse struct{ page *Page }

func (m *Mouse) state() pointerState {
	m.page.mu.Lock()
	defer m.page.mu.Unlock()
	return m.page.pointer
}

func (m *Mouse) update(f func(*pointerState)) {
	m.page.mu.Lock()
	f(&m.page.pointer)
	m.page.mu.Unlock()
}

// Move moves the pointer. While a button is down, the move is part of
// the drag Up makes (vibesurfer draws a path).
func (m *Mouse) Move(x, y float64) error {
	m.update(func(p *pointerState) { p.x, p.y = x, y })
	if m.state().pressed {
		return nil
	}
	return m.page.mouseMove(x, y)
}

// MouseClickOptions are the options of Mouse.Click.
type MouseClickOptions struct {
	Button MouseButton
	// ClickCount is 2 for a double click.
	ClickCount int
}

// Click clicks at (x, y).
func (m *Mouse) Click(x, y float64, options ...MouseClickOptions) error {
	o := firstOr(options)
	if o.ClickCount == 0 {
		o.ClickCount = 1
	}
	m.update(func(p *pointerState) { p.x, p.y = x, y })
	return m.page.clickAt(x, y, o.Button, o.ClickCount)
}

// Dblclick double-clicks at (x, y).
func (m *Mouse) Dblclick(x, y float64) error {
	return m.Click(x, y, MouseClickOptions{ClickCount: 2})
}

// Down presses the button where the pointer is.
func (m *Mouse) Down() error {
	m.update(func(p *pointerState) { p.pressed, p.pressX, p.pressY = true, p.x, p.y })
	return nil
}

// Up releases the button: a click where it was pressed, or a drag to
// where the pointer is now.
func (m *Mouse) Up() error {
	s := m.state()
	m.update(func(p *pointerState) { p.pressed = false })
	if !s.pressed {
		return nil
	}
	if s.pressX == s.x && s.pressY == s.y {
		return m.page.clickAt(s.x, s.y, MouseLeft, 1)
	}
	return m.page.mouseDrag(s.pressX, s.pressY, s.x, s.y)
}

// Wheel scrolls by (dx, dy) where the pointer is, with native wheel input.
func (m *Mouse) Wheel(dx, dy float64) error {
	s := m.state()
	id, err := m.page.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_wheel", id, fmtNum(s.x), fmtNum(s.y), fmtNum(dx), fmtNum(dy)).flag("css").
		flagValue("session", m.page.sessionID).flagValue("mode", m.page.inputMode.String())
	if _, err := m.page.wire.call(req); err != nil {
		return err
	}
	// Let the page see the scroll before the next call reads it.
	_, _ = m.page.Evaluate("() => new Promise((done) => requestAnimationFrame(() => requestAnimationFrame(() => done(0))))")
	return nil
}

// Keyboard is the page's keyboard.
func (p *Page) Keyboard() *Keyboard { return &Keyboard{page: p} }

// Mouse is the page's mouse.
func (p *Page) Mouse() *Mouse { return &Mouse{page: p} }

// clickAt makes a trusted native click at (x, y) in CSS pixels.
func (p *Page) clickAt(x, y float64, button MouseButton, count int) error {
	id, err := p.ensureOpen()
	if err != nil {
		return err
	}
	req := newRequest("vs_click_at", id, fmtCoord(x), fmtCoord(y)).flag("css").
		flagValue("session", p.sessionID).flagValue("token", p.currentToken()).flagValue("mode", p.inputMode.String())
	switch button {
	case MouseRight:
		req.flagValue("button", "right")
	case MouseMiddle:
		req.flagValue("button", "middle")
	}
	if count > 1 {
		req.flagValue("count", strconv.Itoa(min(count, 3)))
	}
	resp, err := p.wire.call(req)
	if err != nil {
		return err
	}
	p.setToken(resp.token)
	return nil
}
