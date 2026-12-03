package lab

// lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts

import (
	"strings"
	"testing"

	ts "github.com/frane/testsurfer/go"
)

func wsURL() string { return strings.Replace(origin, "http", "ws", 1) + "/ws" }

func TestPageWebsocketEventsReportFramesBothWays(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-a.html")
	w := page.WaitForWebSocket()
	must[any](t)(page.Evaluate(
		"(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); s.onopen = () => s.send('hi'); return null; }",
		wsURL()))
	ws := must[*ts.WebSocket](t)(w.Wait())
	equal(t, ws.URL(), wsURL())
	equal(t, must[ts.WsPayload](t)(ws.WaitForFrameSent()), ts.WsPayload{Text: "hi"})
	equal(t, must[ts.WsPayload](t)(ws.WaitForFrameReceived()), ts.WsPayload{Text: "echo:hi"})
	equal(t, eval[string](t, page, "window.__got"), "echo:hi")
}

const ask = "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })"

func TestRouteWebSocketAnswersWithoutAServer(t *testing.T) {
	_, page := start(t)
	ok(t, page.RouteWebSocket("**/mock", func(ws *ts.WebSocketRoute) error {
		ws.OnMessage(func(m ts.WsPayload) error { return ws.Send("mocked:" + m.String()) })
		return nil
	}))
	nav(t, page, "/page/nav-a.html")
	must[any](t)(page.Evaluate("(window.__say = 'ping', null)"))
	equal(t, eval[string](t, page, ask, strings.Replace(wsURL(), "/ws", "/mock", 1)), "mocked:ping")
}

func TestRouteWebSocketWithConnectToServerChangesWhatTheServerSays(t *testing.T) {
	_, page := start(t)
	ok(t, page.RouteWebSocket("**/ws", func(ws *ts.WebSocketRoute) error {
		server, err := ws.ConnectToServer()
		if err != nil {
			return err
		}
		server.OnMessage(func(m ts.WsPayload) error { return ws.Send(strings.ToUpper(m.String())) })
		return nil
	}))
	nav(t, page, "/page/nav-a.html")
	must[any](t)(page.Evaluate("(window.__say = 'abc', null)"))
	equal(t, eval[string](t, page, ask, wsURL()), "ECHO:ABC")
}

func TestWorkerEventsAndWorkerEvaluate(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-a.html")
	w := page.WaitForWorker()
	must[any](t)(page.Evaluate("(window.w = new Worker('/page/worker.js'), null)"))
	worker := must[*ts.Worker](t)(w.Wait())
	if !strings.Contains(worker.URL(), "/page/worker.js") {
		t.Fatal(worker.URL())
	}
	ok(t, ts.ExpectPoll(func() (int, error) { return ts.As[int](worker.Evaluate("() => self.counter + 1")) }).ToEqual(42))
	equal(t, len(page.Workers()), 1)
	equal(t, eval[string](t, page, "() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })"), "worker got hi")
}

func TestConsoleMessagesFromAWorker(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/nav-a.html")
	w := page.WaitForEvent(func(e ts.Event) bool { return e.Name == "console" && e.Console.Text() == "from the worker" })
	must[any](t)(page.Evaluate(`() => { new Worker(URL.createObjectURL(new Blob(['console.log("never")']))); window.w2 = new Worker('/page/worker-log.js'); return null; }`))
	m := must[ts.Event](t)(w.Wait()).Console
	if m.Worker() == nil {
		t.Fatal("the message has no worker")
	}
}

func TestFilechooserFromAButtonThatClicksTheInput(t *testing.T) {
	_, page := start(t)
	nav(t, page, "/page/upload.html")
	w := page.WaitForFileChooser()
	ok(t, page.GetByRole("button", role("Choose files")).Click())
	chooser := must[*ts.FileChooser](t)(w.Wait())
	equal(t, chooser.IsMultiple(), true)
	ok(t, chooser.SetFiles(
		ts.InputFile{Name: "a.txt", MimeType: "text/plain", Buffer: []byte("a")},
		ts.InputFile{Name: "b.txt", MimeType: "text/plain", Buffer: []byte("b")},
	))
	ok(t, expect(page.Locator("#names")).ToHaveText("a.txt,b.txt"))
}
