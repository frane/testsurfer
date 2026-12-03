# frozen_string_literal: true

require "zlib"
require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/websocket.spec.ts, worker.spec.ts and filechooser.spec.ts
RSpec.describe "lab: sockets, workers, file choosers" do
  def ws_url
    "#{origin.sub('http', 'ws')}/ws"
  end

  ASK = "(u) => new Promise((r) => { const s = new WebSocket(u); s.onopen = () => s.send(window.__say); s.onmessage = (e) => r(e.data); })"

  it "page websocket events report frames both ways" do
    page.goto("/page/nav-a.html")
    ws = page.expect_websocket do
      page.evaluate("(u) => { const s = new WebSocket(u); window.__got = new Promise((r) => (s.onmessage = (e) => r(e.data))); " \
                    "s.onopen = () => s.send('hi'); return null; }", arg: ws_url)
    end
    expect(ws.url).to eq(ws_url)
    expect(ws.wait_for_frame_sent).to eq(Testsurfer::WsPayload.new("hi"))
    expect(ws.wait_for_frame_received).to eq(Testsurfer::WsPayload.new("echo:hi"))
    expect(page.evaluate("window.__got")).to eq("echo:hi")
  end

  it "route_web_socket answers without a server" do
    page.route_web_socket("**/mock") do |ws|
      ws.on_message { |m| ws.send("mocked:#{m.text}") }
    end
    page.goto("/page/nav-a.html")
    page.evaluate("(window.__say = 'ping', null)")
    expect(page.evaluate(ASK, arg: ws_url.sub("/ws", "/mock"))).to eq("mocked:ping")
  end

  it "route_web_socket with connect_to_server changes what the server says" do
    page.route_web_socket("**/ws") do |ws|
      server = ws.connect_to_server
      server.on_message { |m| ws.send(m.text.upcase) }
    end
    page.goto("/page/nav-a.html")
    page.evaluate("(window.__say = 'abc', null)")
    expect(page.evaluate(ASK, arg: ws_url)).to eq("ECHO:ABC")
  end

  it "worker events and worker.evaluate" do
    page.goto("/page/nav-a.html")
    worker = page.expect_worker { page.evaluate("(window.w = new Worker('/page/worker.js'), null)") }
    expect(worker.url).to include("/page/worker.js")
    Testsurfer.expect_poll { worker.evaluate("() => self.counter + 1") }.to_equal(42)
    expect(page.workers.length).to eq(1)
    reply = page.evaluate("() => new Promise((r) => { window.w.onmessage = (e) => r(e.data); window.w.postMessage('hi'); })")
    expect(reply).to eq("worker got hi")
  end

  it "console messages from a worker" do
    page.goto("/page/nav-a.html")
    m = page.expect_console_message(predicate: ->(c) { c.text == "from the worker" }) do
      page.evaluate("() => { new Worker(URL.createObjectURL(new Blob(['console.log(\"never\")']))); " \
                    "window.w2 = new Worker('/page/worker-log.js'); return null; }")
    end
    expect(m.worker).not_to be_nil
  end

  it "filechooser from a button that clicks the input" do
    page.goto("/page/upload.html")
    chooser = page.expect_file_chooser { page.get_by_role("button", name: "Choose files").click }
    expect(chooser).to be_multiple
    chooser.set_files([{ name: "a.txt", mime_type: "text/plain", buffer: "a" }, { name: "b.txt", mime_type: "text/plain", buffer: "b" }])
    expect(page.locator("#names")).to have_text("a.txt,b.txt")
  end
end

# lab/tests/tracing.spec.ts
RSpec.describe "lab: tracing" do
  # The entries of a zip (stored or deflated).
  def unzip(buf)
    buf = buf.b
    u16 = ->(at) { buf.byteslice(at, 2).unpack1("v") }
    u32 = ->(at) { buf.byteslice(at, 4).unpack1("V") }
    eocd = buf.bytesize - 22
    eocd -= 1 while u32.(eocd) != 0x06054b50
    p = u32.(eocd + 16)
    out = {}
    u16.(eocd + 10).times do
      method = u16.(p + 10)
      size = u32.(p + 20)
      n = u16.(p + 28)
      x = u16.(p + 30)
      c = u16.(p + 32)
      local = u32.(p + 42)
      name = buf.byteslice(p + 46, n)
      start = local + 30 + u16.(local + 26) + u16.(local + 28)
      data = buf.byteslice(start, size)
      out[name] = method == 8 ? Zlib::Inflate.new(-Zlib::MAX_WBITS).inflate(data) : data
      p += 46 + n + x + c
    end
    out
  end

  it "tracing writes a trace with actions, screenshots and network" do
    file = ENV["KEEP_TRACE"] || File.join(Dir.tmpdir, "lab-trace-#{Process.pid}.zip")
    lab.context.tracing.start(screenshots: true)
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name: "Load").click
    expect(page.get_by_role("listitem")).to have_count(3)
    lab.context.tracing.stop(path: file)
    files = unzip(File.binread(file))
    get = ->(suffix) { files.find { |n, _| n.end_with?(suffix) }&.last.to_s.force_encoding(Encoding::UTF_8) }
    events = get.(".trace").lines.map { |l| JSON.parse(l) }
    expect(events[0]["type"]).to eq("context-options")
    expect(events.any? { |e| e["type"] == "before" && e["method"] == "click" }).to be(true)
    expect(events.any? { |e| e["type"] == "screencast-frame" }).to be(true)
    expect(get.(".network")).to include("/api/items")
  end
end
