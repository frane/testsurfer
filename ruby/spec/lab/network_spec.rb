# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/network.spec.ts
RSpec.describe "lab: network" do
  it "route.fulfill with JSON" do
    page.route("**/api/items") { |r| r.fulfill(json: { items: ["mocked"] }) }
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name: "Load").click
    expect(page.get_by_role("listitem")).to have_text(["mocked"])
  end

  it "route.fetch and modify the response" do
    page.route("**/api/items") do |r|
      res = r.fetch
      body = res.json
      body["items"] << "extra"
      r.fulfill(response: res, json: body)
    end
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name: "Load").click
    expect(page.get_by_role("listitem")).to have_count(4)
  end

  it "route.abort" do
    page.route("**/api/items", &:abort)
    page.goto("/network/fetcher.html")
    page.get_by_role("button", name: "Load").click
    expect(page.locator("#err")).to have_text("failed")
  end

  it "route.continue with an added header" do
    page.route("**/api/echo-headers") { |r, req| r.continue(headers: req.headers.merge("x-lab" => "yes")) }
    page.goto("/network/headers.html")
    page.get_by_role("button", name: "Send").click
    expect(page.locator("#o")).to have_text("yes")
  end

  it "set_extra_http_headers" do
    page.set_extra_http_headers({ "x-lab" => "extra" })
    page.goto("/network/headers.html")
    page.get_by_role("button", name: "Send").click
    expect(page.locator("#o")).to have_text("extra")
  end

  it "wait for response and request events" do
    page.goto("/network/fetcher.html")
    seen = Queue.new
    page.on("request") { |r| seen << r.url }
    res = page.expect_response("**/api/items") { page.get_by_role("button", name: "Load").click }
    expect(res.status).to eq(200)
    expect(res.json).to eq({ "items" => %w[alpha bravo charlie] })
    urls = []
    urls << seen.pop until seen.empty?
    expect(urls).to include(end_with("/api/items"))
  end

  it "a routed document" do
    page.route("**/network/virtual.html") { |r| r.fulfill(body: "<h1>Made up</h1>", content_type: "text/html") }
    page.goto("/network/virtual.html")
    expect(page.get_by_role("heading")).to have_text("Made up")
  end

  it "an aborted image" do
    page.route("**/*.png", &:abort)
    page.goto("/network/image.html")
    expect(page.locator("#o")).to have_text("error")
  end

  it "goto follows redirects and returns the final response" do
    res = page.goto("/redirect")
    expect(res).not_to be_nil
    expect(res.url).to end_with("/network/landed.html")
    from = res.request.redirected_from
    expect(from).not_to be_nil
    expect(from.url).to end_with("/redirect-2")
    expect(page.get_by_role("heading")).to have_text("Landed")
  end

  it "cookies set by the server, and add_cookies" do
    lab.context.add_cookies([{ name: "pre", value: "set", url: "#{origin}/" }])
    page.goto("/network/cookie.html")
    page.get_by_role("button", name: "Cookie").click
    expect(page.locator("#o")).to contain_text("lab=1")
    expect(page.locator("#o")).to contain_text("pre=set")
  end
end

# lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts
RSpec.describe "lab: HAR, video, screencast" do
  def webm?(path)
    b = File.binread(path)
    b.bytesize > 1000 && b.bytes.first(4) == [0x1a, 0x45, 0xdf, 0xa3]
  rescue SystemCallError
    false
  end

  it "record_har writes the exchanges; route_from_har answers from them" do
    file = File.join(temp_dir("lab-har"), "items.har")
    rec = lab.browser.new_context(record_har_path: file, record_har_url_filter: "**/api/**")
    p1 = rec.new_page
    p1.goto("#{origin}/network/fetcher.html")
    p1.get_by_role("button", name: "Load").click
    expect(p1.get_by_role("listitem")).to have_count(3)
    rec.close
    har = JSON.parse(File.read(file))
    entry = har["log"]["entries"].find { |e| e["request"]["url"].end_with?("/api/items") }
    expect(entry).not_to be_nil
    expect(entry["response"]["content"]["text"]).to include("alpha")
    entry["response"]["content"]["text"] = JSON.generate({ items: %w[from the har file] })
    File.write(file, JSON.generate(har))

    ctx = lab.browser.new_context
    p2 = ctx.new_page
    p2.route_from_har(file, url: "**/api/**")
    p2.goto("#{origin}/network/fetcher.html")
    p2.get_by_role("button", name: "Load").click
    expect(p2.get_by_role("listitem")).to have_count(4)
    ctx.close
  end

  it "record_video writes a video when the page closes" do
    dir = temp_dir("lab-video")
    ctx = lab.browser.new_context(record_video_dir: dir)
    p = ctx.new_page
    p.goto("#{origin}/page/nav-a.html")
    p.wait_for_timeout(500)
    p.close
    file = p.video.path
    expect(webm?(file)).to be(true)
    expect(File.dirname(file)).to eq(dir)
    expect(File.extname(file)).to eq(".webm")
    ctx.close
  end

  it "screencast frames, a video and annotations" do
    file = File.join(temp_dir("lab-cast"), "cast.webm")
    frames = 0
    lock = Mutex.new
    page.goto("/actions/click.html")
    cast = page.screencast.start(path: file) { lock.synchronize { frames += 1 } }
    page.screencast.show_chapter("Clicking", description: "one button", duration: 300)
    overlay = page.screencast.show_overlay("<b id=\"note\">note</b>")
    page.wait_for_timeout(600)
    overlay.dispose
    cast.dispose
    expect(lock.synchronize { frames }).to be > 0
    expect(webm?(file)).to be(true)
  end
end
