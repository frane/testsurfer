"""lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts"""

from lab_server import origin

from testsurfer import expect, expect_poll


def ws_url():
    return origin().replace("http", "ws", 1) + "/ws"


def test_page_websocket_events_report_frames_both_ways(page):
    page.goto("/page/nav-a.html")
    with page.expect_websocket() as info:
        page.evaluate(
            "(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); s.onopen = () => s.send('hi'); return null; }",
            ws_url(),
        )
    ws = info.value
    assert ws.url == ws_url()
    assert ws.wait_for_frame_sent() == "hi"
    assert ws.wait_for_frame_received() == "echo:hi"
    assert page.evaluate("window.__got") == "echo:hi"


ASK = "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })"


def test_route_web_socket_answers_without_a_server(page):
    def handler(ws):
        ws.on_message(lambda m: ws.send(f"mocked:{m}"))

    page.route_web_socket("**/mock", handler)
    page.goto("/page/nav-a.html")
    page.evaluate("(window.__say = 'ping', null)")
    assert page.evaluate(ASK, ws_url().replace("/ws", "/mock")) == "mocked:ping"


def test_route_web_socket_with_connect_to_server_changes_what_the_server_says(page):
    def handler(ws):
        server = ws.connect_to_server()
        server.on_message(lambda m: ws.send(m.upper()))

    page.route_web_socket("**/ws", handler)
    page.goto("/page/nav-a.html")
    page.evaluate("(window.__say = 'abc', null)")
    assert page.evaluate(ASK, ws_url()) == "ECHO:ABC"


def test_worker_events_and_worker_evaluate(page):
    page.goto("/page/nav-a.html")
    with page.expect_worker() as info:
        page.evaluate("(window.w = new Worker('/page/worker.js'), null)")
    worker = info.value
    assert "/page/worker.js" in worker.url
    expect_poll(lambda: worker.evaluate("() => self.counter + 1")).to_equal(42)
    assert len(page.workers) == 1
    reply = page.evaluate("() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })")
    assert reply == "worker got hi"


def test_console_messages_from_a_worker(page):
    page.goto("/page/nav-a.html")
    with page.expect_console_message(lambda m: m.text == "from the worker") as info:
        page.evaluate(
            "() => { new Worker(URL.createObjectURL(new Blob(['console.log(\"never\")']))); window.w2 = new Worker('/page/worker-log.js'); return null; }"
        )
    assert info.value.worker is not None


def test_filechooser_from_a_button_that_clicks_the_input(page):
    page.goto("/page/upload.html")
    with page.expect_file_chooser() as info:
        page.get_by_role("button", name="Choose files").click()
    chooser = info.value
    assert chooser.is_multiple()
    chooser.set_files(
        [
            {"name": "a.txt", "mimeType": "text/plain", "buffer": b"a"},
            {"name": "b.txt", "mimeType": "text/plain", "buffer": b"b"},
        ]
    )
    expect(page.locator("#names")).to_have_text("a.txt,b.txt")
