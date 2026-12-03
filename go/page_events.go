package testsurfer

// Events, routes and bindings on a page. The events come from the
// context's stream (see events.go); a page in a context opened without
// interception has none, and these calls say so.

import "time"

func (p *Page) needEvents(what string) error { return p.context.needEvents(what) }

// On runs f for every event this page reports. It returns an id for RemoveListener.
func (p *Page) On(f func(Event)) uint64 { return p.events.addListener(f) }

// RemoveListener removes a listener On added.
func (p *Page) RemoveListener(id uint64) { p.events.removeListener(id) }

// OnDialog answers every dialog with handler (accept or dismiss it
// there). A dialog with no handler is dismissed, as in Playwright.
func (p *Page) OnDialog(handler func(*Dialog) error) { p.events.addDialogHandler(handler, false) }

// OnceDialog answers the next dialog with handler.
func (p *Page) OnceDialog(handler func(*Dialog) error) { p.events.addDialogHandler(handler, true) }

// ExposeFunction makes name(...args) in the page call f here and
// resolve with its result, as Playwright's exposeFunction. It survives
// navigations.
func (p *Page) ExposeFunction(name string, f func(args []any) (any, error)) error {
	if err := p.needEvents("page.exposeFunction"); err != nil {
		return err
	}
	if err := p.events.addBinding(name, f); err != nil {
		return err
	}
	script := bindingScript(name)
	if err := p.AddInitScript(script); err != nil {
		return err
	}
	if p.openID() != "" {
		_, _ = p.Evaluate("(" + script + ", 0)")
	}
	return nil
}

// RouteOptions are the options of Page.Route.
type RouteOptions struct {
	// Times limits the route to the first n matching requests; 0 for all.
	Times int
}

// Route answers every request of this page whose URL matches url (a **
// glob, an exact URL, or a pattern) with handler. Later routes go first.
func (p *Page) Route(url any, handler func(*Route) error, options ...RouteOptions) error {
	if err := p.needEvents("page.route"); err != nil {
		return err
	}
	m, err := newURLMatcher(url, p.resolveURL)
	if err != nil {
		return err
	}
	p.events.addRoute(m, handler, firstOr(options).Times)
	return p.context.hub.syncRouting(p.context.browser.wire, p.context.sessionID)
}

// UnrouteAll removes every route of this page.
func (p *Page) UnrouteAll() error {
	p.events.clearRoutes()
	return p.context.hub.syncRouting(p.context.browser.wire, p.context.sessionID)
}

// WaitForEvent waits for the next event test accepts. Call it before
// the action that causes the event, then Wait. The timeout defaults to
// the action timeout.
func (p *Page) WaitForEvent(test func(Event) bool, timeout ...time.Duration) *Waiter[Event] {
	t := p.currentTimeouts().Action
	if len(timeout) > 0 {
		t = timeout[0]
	}
	return p.events.waiter(test, t, "page.waitForEvent")
}

// WaitForPopup waits for the next popup this page opens.
func (p *Page) WaitForPopup() *Waiter[*Page] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "popup" }), func(e Event) *Page { return e.Page })
}

// WaitForClose waits for the page to close.
func (p *Page) WaitForClose() *Waiter[struct{}] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "close" }), func(Event) struct{} { return struct{}{} })
}

// WaitForConsoleMessage waits for the next console message.
func (p *Page) WaitForConsoleMessage() *Waiter[*ConsoleMessage] {
	return mapWaiter(p.WaitForEvent(func(e Event) bool { return e.Name == "console" }), func(e Event) *ConsoleMessage { return e.Console })
}

// WaitForRequest waits for the next request whose URL matches url.
func (p *Page) WaitForRequest(url any) *Waiter[*Request] {
	m, err := newURLMatcher(url, p.resolveURL)
	if err != nil {
		return &Waiter[*Request]{wait: func() (*Request, error) { return nil, err }}
	}
	w := p.WaitForEvent(func(e Event) bool { return e.Name == "request" && m.matches(e.Request.url) })
	return mapWaiter(w, func(e Event) *Request { return e.Request })
}

// WaitForResponse waits for the next response whose URL matches url.
func (p *Page) WaitForResponse(url any) *Waiter[*Response] {
	m, err := newURLMatcher(url, p.resolveURL)
	if err != nil {
		return &Waiter[*Response]{wait: func() (*Response, error) { return nil, err }}
	}
	w := p.WaitForEvent(func(e Event) bool { return e.Name == "response" && m.matches(e.Response.url) })
	return mapWaiter(w, func(e Event) *Response { return e.Response })
}

// ConsoleMessages are up to 200 recent console messages.
func (p *Page) ConsoleMessages() []*ConsoleMessage {
	p.events.mu.Lock()
	defer p.events.mu.Unlock()
	return append([]*ConsoleMessage(nil), p.events.console...)
}

// PageErrors are up to 200 recent uncaught errors.
func (p *Page) PageErrors() []*PageError {
	p.events.mu.Lock()
	defer p.events.mu.Unlock()
	return append([]*PageError(nil), p.events.errors...)
}

// Requests are up to 100 recent requests.
func (p *Page) Requests() []*Request {
	p.events.mu.Lock()
	defer p.events.mu.Unlock()
	return append([]*Request(nil), p.events.requests...)
}
