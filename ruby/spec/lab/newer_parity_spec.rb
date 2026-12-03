# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/newer.spec.ts
RSpec.describe "lab: newer APIs" do
  it "console messages, page errors and requests" do
    page.goto("/page/nav-a.html")
    page.evaluate("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }")
    Testsurfer.expect_poll { page.page_errors.any? { |e| e.message == "boom" } }.to_equal(true)
    msgs = page.console_messages
    expect(msgs.map(&:text)).to include("one")
    expect(msgs.find { |m| m.text == "two" }&.type).to eq("warning")
    page.evaluate("fetch('/api/items').then(() => null)")
    Testsurfer.expect_poll { page.requests.any? { |r| r.url.end_with?("/api/items") } }.to_equal(true)
  end

  it "page local_storage and session_storage" do
    page.goto("/page/storage.html")
    page.local_storage.set_item("k", "v")
    expect(page.local_storage.get_item("k")).to eq("v")
    expect(page.evaluate("localStorage.getItem('k')")).to eq("v")
    page.session_storage.set_item("s", "1")
    expect(page.session_storage.items.find { |i| i["name"] == "s" }&.fetch("value")).to eq("1")
    page.local_storage.clear
    expect(page.local_storage.items).to eq([])
  end

  it "request.new_context keeps its own cookies" do
    api = Testsurfer.request.new_context(base_url: origin)
    api.get("/set-cookie")
    echoed = api.get("/cookies").json
    expect(echoed["cookie"]).to include("lab=1")
    expect(api.storage_state["cookies"].map { |c| c["name"] }).to include("lab")
    api.dispose
  end

  it "locator.normalize and locator.drop" do
    page.goto("/page/dropzone.html")
    n = page.locator("#zone").normalize
    expect(n).to have_text("Drop here")
    page.locator("#zone").drop(files: [{ name: "n.txt", mime_type: "text/plain", buffer: "hey" }], data: { "text/plain" => "plain" })
    expect(page.locator("#out")).to have_text("n.txt:hey|plain")
  end

  it "page.eval_on_selector reads the first match, eval_on_selector_all all of them" do
    page.set_content("<ul><li>a</li><li>b</li><li>c</li></ul>")
    expect(page.eval_on_selector("li", "(e) => e.textContent")).to eq("a")
    expect(page.eval_on_selector_all("li", "(es) => es.map((e) => e.textContent).join('')")).to eq("abc")
    expect { page.eval_on_selector("p", "(e) => e.textContent") }
      .to raise_error(Testsurfer::Error, /page\.\$eval: Failed to find element matching selector "p"/)
  end

  it "Chromium-only APIs fail as on Playwright WebKit" do
    expect { page.pdf }.to raise_error(Testsurfer::Error, /only supported/i)
  end

  it "launch_persistent_context keeps cookies and storage in its directory" do
    dir = File.join(Dir.tmpdir, "lab-profile-#{Process.pid}")
    FileUtils.rm_rf(dir)
    url = "#{origin}/page/storage.html"
    a = Testsurfer::Browser.launch_persistent_context(dir)
    p1 = a.new_page
    p1.goto(url)
    p1.evaluate("localStorage.setItem('kept', 'yes')")
    a.add_cookies([{ name: "kept", value: "yes", url: url, expires: Time.now.to_i + 3600 },
                   { name: "session", value: "gone", url: url }])
    a.close
    b = Testsurfer::Browser.launch_persistent_context(dir)
    p2 = b.new_page
    p2.goto(url)
    expect(p2.evaluate("localStorage.getItem('kept')")).to eq("yes")
    cookies = p2.evaluate("document.cookie")
    expect(cookies).to include("kept=yes")
    expect(cookies).not_to include("session=")
    b.close
    FileUtils.rm_rf(dir)
  end
end

# lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's runner, not the browser API)
RSpec.describe "lab: parity" do
  it "route an image on a loopback host" do
    pixel = Base64.decode64("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7")
    page.route("**/parity/missing.png") { |r| r.fulfill(body: pixel, content_type: "image/gif") }
    page.expect_request("**/parity/missing.png") { page.goto("/parity/image.html") }
    expect(page.locator("#state")).to have_text("loaded 1")
  end

  it "mouse.wheel is a trusted wheel that scrolls the box" do
    page.goto("/parity/wheel.html")
    page.mouse.move(150, 100)
    page.mouse.wheel(0, 300)
    expect(page.locator("#log")).to have_text("trusted down")
    Testsurfer.expect_poll { page.locator("#box").evaluate("(b) => b.scrollTop").positive? }.to_equal(true)
    expect(page.evaluate("window.scrollY")).to eq(0)
  end

  it "page.request shares the context cookies both ways" do
    page.goto("/network/cookie.html")
    lab.context.add_cookies([{ name: "from_test", value: "1", url: "#{origin}/" }])
    echoed = page.request.get("/cookies").json
    expect(echoed["cookie"]).to include("from_test=1")
    page.request.get("/set-cookie")
    expect(lab.context.cookies.map { |c| c["name"] }).to include("lab")
    expect(page.evaluate("document.cookie")).to include("lab=1")
  end

  it "cookies, clear_cookies and an HttpOnly cookie" do
    page.goto("/network/cookie.html")
    url = page.url
    lab.context.add_cookies([{ name: "ho", value: "x", url: url, httpOnly: true }, { name: "js", value: "y", url: url }])
    jar = lab.context.cookies(url)
    expect(jar.find { |c| c["name"] == "ho" }&.fetch("httpOnly")).to be(true)
    expect(page.evaluate("document.cookie")).not_to include("ho=")
    lab.context.clear_cookies(name: "js")
    expect(lab.context.cookies.map { |c| c["name"] }).to eq(["ho"])
    lab.context.clear_cookies
    expect(lab.context.cookies).to eq([])
  end

  it "storage_state carries cookies and localStorage to a new context" do
    page.goto("/page/storage.html")
    page.evaluate("localStorage.setItem('kept', 'yes')")
    lab.context.add_cookies([{ name: "kept", value: "yes", url: page.url }])
    state = lab.context.storage_state
    nxt = lab.browser.new_context(storage_state: state)
    p2 = nxt.new_page
    p2.goto(page.url)
    expect(p2.evaluate("localStorage.getItem('kept')")).to eq("yes")
    expect(p2.evaluate("document.cookie")).to include("kept=yes")
    nxt.close
  end

  it "emulate_media reaches a cross-origin stylesheet" do
    page.goto("/parity/media.html")
    bg = -> { page.evaluate("getComputedStyle(document.body).backgroundColor") }
    page.emulate_media(color_scheme: "light")
    Testsurfer.expect_poll(&bg).to_equal("rgb(255, 255, 255)")
    page.emulate_media(color_scheme: "dark")
    Testsurfer.expect_poll(&bg).to_equal("rgb(0, 0, 0)")
  end

  it "emulate_media contrast" do
    page.goto("/parity/media.html")
    more = "matchMedia('(prefers-contrast: more)').matches"
    page.emulate_media(contrast: "more")
    expect(page.evaluate(more)).to be(true)
    page.emulate_media(contrast: "no-preference")
    expect(page.evaluate(more)).to be(false)
  end

  it "a response the service worker builds is reported" do
    # A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
    port = origin.split(":").last
    page.goto("http://sw.localhost:#{port}/parity/sw.html")
    expect(page.locator("#state")).to have_text("ready")
    r = page.expect_response("**/parity/built") do
      expect(page.evaluate("window.ask()")).to eq("from the worker")
    end
    expect(r.from_service_worker?).to be(true)
    expect(r.text).to eq("from the worker")
  end
end
