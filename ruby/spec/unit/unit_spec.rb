# frozen_string_literal: true

require_relative "../spec_helper"

RSpec.describe "wire encoding" do
  W = Testsurfer::Wire unless defined?(W)

  it "encodes a primitive, arguments and sorted flags" do
    r = W::Request.new("vs_capture").arg("7").flag_value("viewport", "mobile").flag("full-page")
    expect(r.encode).to eq("vs_capture 7 --full-page --viewport=mobile\n")
  end

  it "quotes arguments with spaces and empty ones" do
    expect(W::Request.new("vs_act").arg("2").arg("fill").arg("with spaces").encode).to eq("vs_act 2 fill \"with spaces\"\n")
    expect(W::Request.new("vs_open").arg("").encode).to eq("vs_open \"\"\n")
    expect(W::Request.new("vs_session_open").flag_value("policy", "strict mode").encode).to eq("vs_session_open --policy=\"strict mode\"\n")
  end

  it "keeps a multi-line argument on one line" do
    line = W::Request.new("vs_inspect").arg("eval").arg("1").arg("a\tb /\\d+/ \"q\"\nnext").encode
    expect(line.count("\n")).to eq(1)
    expect(line).to eq("vs_inspect eval 1 \"a\\tb /\\\\d+/ \\\"q\\\"\\nnext\"\n")
  end

  it "parses envelopes, warnings and bodies" do
    r = W.parse_response(["? nav", "@0123456789abcdef", "result={\"k\":\"ok\"}", "+3@1 btn \"Go\""])
    expect(r.token).to eq("0123456789abcdef")
    expect(r.warnings).to eq(["nav"])
    expect(r.result_line).to eq("{\"k\":\"ok\"}")
    expect(r.after_result).to eq(["+3@1 btn \"Go\""])
  end

  it "turns an error envelope into a DaemonError with its code" do
    expect { W.parse_response(["! NOT_FOUND page=p_9 \"two words\""]) }.to raise_error(Testsurfer::DaemonError) { |e|
      expect(e.code).to eq("NOT_FOUND")
      expect(e.args).to eq(["page=p_9", "two words"])
      expect(e.message).to eq("vibesurfer error: NOT_FOUND page=p_9 two words")
    }
  end

  it "reads the daemon line of vs_status" do
    expect(Testsurfer::Browser.daemon_line(["daemon\tversion=0.3.0\tproto=1\tflags=actDeltas,locate"]))
      .to eq(["0.3.0", %w[actDeltas locate]])
  end
end

RSpec.describe "daemon download" do
  it "reads checksums.txt by asset name" do
    sums = "#{'a' * 64}  vs-v1-x.tar.gz\n#{'B' * 64}  vs-v1-y.zip\n"
    expect(Testsurfer::Daemon.checksum_for(sums, "vs-v1-y.zip")).to eq("b" * 64)
    expect(Testsurfer::Daemon.checksum_for(sums, "vs-v1-z.zip")).to be_nil
    expect(Testsurfer::Daemon.checksum_for("short  vs-v1-x.tar.gz\n", "vs-v1-x.tar.gz")).to be_nil
  end

  it "names the pinned release asset" do
    expect(Testsurfer::Daemon.asset_name("aarch64-apple-darwin", "tar.gz")).to eq("vs-v0.3.6-aarch64-apple-darwin.tar.gz")
  end
end

RSpec.describe "selectors and chains" do
  def describe_sel(s)
    Testsurfer::Selector.steps(s).describe
  end

  it "reads engines and chains as Playwright prints them" do
    expect(describe_sel("#a >> .b")).to eq("locator('#a').locator('.b')")
    expect(describe_sel("text=Sign in")).to eq("getByText('Sign in')")
    expect(describe_sel("text=\"Sign in\"")).to eq("getByText('Sign in', { exact: true })")
    expect(describe_sel("'Sign in'i")).to eq("getByText('Sign in')")
    expect(describe_sel("text=/sign in/i")).to eq("getByText(/sign in/i)")
    expect(describe_sel("//div[@id='x']")).to eq("locator('xpath=//div[@id=\\'x\\']')")
    expect(describe_sel("data-testid=save")).to eq("locator('data-testid=save')")
    expect(describe_sel("li >> nth=1")).to eq("locator('li').nth(1)")
    expect(describe_sel("button >> visible=true")).to eq("locator('button').filter({ visible: true })")
  end

  it "does not split inside quotes and brackets" do
    expect(Testsurfer::Selector.split_top("a[title=\"x >> y\"] >> b", ">>")).to eq(["a[title=\"x >> y\"] ", " b"])
    expect(Testsurfer::Selector.split_top("text=/let's/ >> span", ">>")).to eq(["text=/let's/ ", " span"])
  end

  it "takes Playwright's role selector attributes" do
    expect(describe_sel("role=button[name=\"OK\"i]")).to eq("getByRole('button', { name: 'OK' })")
    expect(describe_sel("role=button[name=\"OK\"s]")).to eq("getByRole('button', { name: 'OK', exact: true })")
    expect(describe_sel("role=checkbox[checked=mixed]")).to eq("getByRole('checkbox', { checked: 'mixed' })")
    expect(describe_sel("role=heading[level=2]")).to eq("getByRole('heading', { level: 2 })")
    expect(describe_sel("role=button[name=/o+k/]")).to eq("getByRole('button', { name: /o+k/ })")
    expect(describe_sel("role=button[name*=\"O\"]")).to eq("getByRole('button', { name: 'O' })")
    bad = Testsurfer::Selector.steps("role=button[checked]").steps[0].query
    expect(bad[:message]).to include("only supported for roles")
    expect(Testsurfer::Selector.steps("role=button[foo=1]").steps[0].query[:message]).to include("Unknown attribute \"foo\"")
    expect(Testsurfer::Selector.steps("role=button[name^=\"O\"]").steps[0].query[:message]).to include("cannot use ^=")
  end

  it "keeps the marked part of a capture" do
    c = Testsurfer::Selector.steps("*css=article >> text=Read")
    expect(c.steps.length).to eq(1)
    expect(c.steps[0].capture).to be(true)
    expect(c.steps[0].filters[0].has).not_to be_nil
  end

  it "builds the wire form the engine reads" do
    c = Testsurfer::Chain.of(Testsurfer::Query.new(:css, selector: "#b", light: false))
    expect(c.wire).to eq([{ "q" => { "k" => "css", "sel" => "#b", "light" => false }, "f" => [], "i" => nil }])
    role = Testsurfer::ByRole.new(name: "OK")
    role.name_full = true
    expect(role.wire).to eq({ "name" => { "s" => "OK", "full" => true } })
    bad = Testsurfer::Chain.of(Testsurfer::Query.new(:invalid, selector: "x", message: "nope"))
    expect { bad.wire_checked }.to raise_error(Testsurfer::Query::InvalidSelector, "Error: nope")
  end

  it "adds a self step for an index after an index" do
    c = Testsurfer::Chain.new([Testsurfer::Step.new(Testsurfer::Query.new(:css, selector: "li"), index: 1)])
    again = c.with_last { |s| s.index = 0 }
    expect(again.steps.length).to eq(2)
    expect(again.describe).to eq("locator('li').nth(1).first()")
    expect(Testsurfer::Query.quote("it's")).to eq("'it\\'s'")
  end

  it "maps Ruby regexps to JavaScript flags" do
    expect(Testsurfer::TextMatch.wire(/a.b/im, false)).to eq({ "re" => ["a.b", "is"] })
    expect(Testsurfer::TextMatch.literal(Testsurfer.re("a'b", "i"))).to eq("/a'b/i")
  end
end

RSpec.describe "values to and from the page" do
  S = Testsurfer::Serialize unless defined?(S)

  it "round-trips objects through the tagged form" do
    v = { "a" => [1, "x", { "b" => nil }] }
    tagged = S.encode(v)
    expect(tagged["$t"]).to eq("o")
    expect(S.decode(tagged)).to eq(v)
  end

  it "brings back what JSON cannot hold as its nearest form" do
    expect(S.decode({ "$t" => "u" })).to be_nil
    expect(S.decode({ "$t" => "n", "v" => "NaN" })).to be_nil
    expect(S.decode({ "$t" => "d", "v" => "2026-01-02T03:04:05.000Z" })).to eq("2026-01-02T03:04:05.000Z")
    expect(S.decode({ "$t" => "r", "v" => ["a+", "gi"] })).to eq("/a+/gi")
    expect(S.decode({ "$t" => "node", "v" => "DIV" })).to eq({})
    expect(S.decode({ "$t" => "map", "v" => [["k", 1]] })).to eq({ "k" => 1 })
    expect(S.decode({ "$t" => "set", "v" => [1, 2] })).to eq([1, 2])
  end

  it "encodes Ruby values JSON has no form for" do
    expect(S.encode(Time.utc(2024, 1, 1))).to eq({ "$t" => "d", "v" => "2024-01-01T00:00:00.000Z" })
    expect(S.encode(Float::NAN)).to eq({ "$t" => "n", "v" => "NaN" })
    expect(S.encode(-Float::INFINITY)).to eq({ "$t" => "n", "v" => "-Infinity" })
    expect(S.encode({ "$handle" => 7 })).to eq({ "$t" => "h", "v" => 7 })
    expect(S.encode(Testsurfer::JS.bigint("41"))).to eq({ "$t" => "b", "v" => "41" })
    expect(Testsurfer::JS.date_ms(0)).to eq({ "$js" => { "$t" => "d", "v" => "1970-01-01T00:00:00.000Z" } })
  end
end

RSpec.describe "URLs, globs, cookies, clock" do
  it "resolves relative URLs against the base" do
    expect(Testsurfer.join_url("http://h:1", "/a")).to eq("http://h:1/a")
    expect(Testsurfer.join_url("http://h:1/app/x.html", "y.html")).to eq("http://h:1/app/y.html")
    expect(Testsurfer.join_url("http://h:1/app/", "?q=1")).to eq("http://h:1/app/?q=1")
    html = "<p>a & b é</p>"
    expect(Testsurfer.percent_decode(Testsurfer.percent_encode(html))).to eq(html)
  end

  it "turns globs into patterns" do
    expect(Testsurfer::Navigation.glob_to_regex("**/nav-b.html")).to eq("^.*/?nav-b\\.html$")
    expect(Testsurfer::Navigation.glob_to_regex("http://h/*.{png,jpg}")).to eq("^http://h/[^/]*\\.(png|jpg)$")
    expect(Testsurfer::Navigation.glob_to_regex("index\\?hello")).to eq("^index\\?hello$")
    m = Testsurfer::UrlMatcher.new("**/api/*") { |s| "http://h#{s}" }
    expect(m.match?("http://h/api/items")).to be(true)
    expect(m.match?("http://h/api/a/b")).to be(false)
    expect(Testsurfer::UrlMatcher.new("/x") { |s| "http://h#{s}" }.match?("http://h/x")).to be(true)
    expect(Testsurfer::UrlMatcher.new(/ITEMS$/i) { |s| s }.match?("http://h/api/items")).to be(true)
  end

  it "splits URLs for cookies and matches domain and path" do
    k = Testsurfer::Cookies
    expect(k.url_parts("http://127.0.0.1:4173/a/b.html?x")).to eq(["http", "127.0.0.1", "/a/b.html"])
    expect(k.url_parts("https://Ex.com")).to eq(["https", "ex.com", "/"])
    c = { "name" => "a", "value" => "1", "domain" => "h.test", "path" => "/app", "expires" => -1, "httpOnly" => false,
          "secure" => false, "sameSite" => "Lax" }
    expect(k.goes_with?(c, "http://h.test/app/x")).to be(true)
    expect(k.goes_with?(c, "http://h.test/apple")).to be(false)
    expect(k.goes_with?(c, "http://other.test/app")).to be(false)
    w = k.to_wire({ name: "n", value: "v", url: "http://h.test/a/b.html" })
    expect([w["domain"], w["path"]]).to eq(["h.test", "/a/"])
  end

  it "reads clock times and spans" do
    expect(Testsurfer::Clock.iso_millis("2024-02-02T08:00:00Z")).to eq(1_706_860_800_000)
    expect(Testsurfer::Clock.iso_millis("2030-01-01T00:00:00Z")).to eq(1_893_456_000_000)
    expect(Testsurfer::Clock.iso_millis("2024-02-02T09:00:00+01:00")).to eq(1_706_860_800_000)
    expect(Testsurfer::Clock.span_ms("01:00:00")).to eq(3_600_000)
    expect(Testsurfer::Clock.span_ms("30")).to eq(30_000)
  end

  it "prints coordinates as the Rust port does" do
    expect(Testsurfer.fmt_coord(100.0)).to eq("100")
    expect(Testsurfer.fmt_coord(12.345)).to eq("12.35")
  end
end

RSpec.describe "the stream" do
  it "parses vs_net_poll lines into events" do
    lines = ["req 3 GET http://h/a.png type=image nav=0", "h Accept: image/*", "res 3 200 http://h/a.png OK",
             "h Content-Type: image/png", "h Set-Cookie: a=1", "h Set-Cookie: b=2", "fin 3 size=10",
             "page p_1 p_2 http://h/child.html", "dialog p_1 7 confirm aGk= "]
    ev = Testsurfer::Net.parse_stream(lines)
    expect(ev[0]).to include(type: :req, id: 3, kind: "image", nav: false)
    expect(ev[0][:headers]["accept"]).to eq("image/*")
    expect(ev[1][:headers]["set-cookie"]).to eq("a=1, b=2")
    expect(ev[2]).to eq({ type: :fin, id: 3 })
    expect(ev[3]).to include(opener: "p_1", page: "p_2")
    expect(ev[4]).to include(type: :dialog, id: 7, kind: "confirm", message: "hi", default: "")
  end
end

RSpec.describe "assertion messages" do
  E = Testsurfer::Expect unless defined?(E)

  it "reads as Playwright prints a text failure" do
    spec = E::Spec.new("toHaveText", "expected", "\"Saved\"")
    last = E::Sample.new(found: true, received: "\"Saving\"")
    msg = E.render("locator", "locator('#s')", spec, false, 5000, last, nil, nil)
    expect(msg).to eq("expect(locator).toHaveText(expected) failed\n\nLocator:  locator('#s')\nExpected: \"Saved\"\n" \
                      "Received: \"Saving\"\nTimeout:  5000ms\n\nCall log:\n  - Expect \"toHaveText\" with timeout 5000ms\n" \
                      "  - waiting for locator('#s')\n    - unexpected value \"Saving\"\n")
  end

  it "says not found for a missing element" do
    spec = E::Spec.new("toBeVisible", "", "visible")
    msg = E.render("locator", "locator('#x')", spec, false, 100, E::Sample.new(found: false), nil, nil)
    expect(msg).to include("Expected: visible\nTimeout: 100ms\nError: element(s) not found")
  end

  it "diffs lists" do
    expect(E.array_diff(%w[a b], %w[a c], [true, false]))
      .to eq("- Expected  - 1\n+ Received  + 1\n\n  Array [\n    \"a\",\n-   \"b\",\n+   \"c\",\n  ]")
  end

  it "prints errors as one Error line" do
    expect(E.error_line(Testsurfer::JavaScriptError.new("locator.x: Error: bad selector"))).to eq(["Error: bad selector", false])
    expect(E.error_line(Testsurfer::JavaScriptError.new("Error: bad selector"))).to eq(["Error: bad selector", true])
    expect(E.error_line(Testsurfer::ContextDestroyedError.new("Execution context was destroyed")))
      .to eq(["Error: Execution context was destroyed", false])
  end
end

RSpec.describe "PNG and snapshots" do
  def solid(w, h, px)
    Testsurfer::PNG::Image.new(w, h, (px * (w * h)).pack("C*"))
  end

  it "round-trips a PNG and counts changed pixels" do
    a = solid(4, 2, [10, 20, 30, 255])
    back = Testsurfer::PNG.decode(Testsurfer::PNG.encode(a))
    expect([back.width, back.height]).to eq([4, 2])
    expect(back.rgba).to eq(a.rgba)
    b = solid(4, 2, [10, 20, 30, 255])
    b.rgba.setbyte(0, 200)
    expect(Testsurfer::Snapshot.diff(a, b, 0.2)[0]).to eq(1)
    # Within the threshold: 0.2 * 255 = 51.
    b.rgba.setbyte(0, 50)
    expect(Testsurfer::Snapshot.diff(a, b, 0.2)[0]).to eq(0)
  end

  it "names baselines per platform" do
    expect(Testsurfer::Snapshot.snapshot_path("Home Page.png")).to end_with("Home-Page-#{Testsurfer::Snapshot.platform}.png")
  end
end
