# frozen_string_literal: true

require_relative "../spec_helper"
require_relative "../support/lab"

# lab/tests/clock.spec.ts
RSpec.describe "lab: clock" do
  def iso
    page.evaluate("new Date().toISOString()")
  end

  it "install, fast_forward and run_for drive timers and Date" do
    page.clock.install(time: "2024-02-02T08:00:00Z")
    page.goto("/page/timer5.html")
    expect(iso).to start_with("2024-02-02T08:00:0")
    expect(page.locator("#o")).to have_text("wait")
    page.clock.run_for(5100)
    expect(page.locator("#o")).to have_text("ready")
    page.clock.fast_forward("01:00:00")
    expect(iso).to start_with("2024-02-02T09:00:")
  end

  it "pause_at holds time, resume lets it run" do
    page.goto("/page/timer.html")
    page.clock.pause_at("2030-01-01T00:00:00Z")
    a = page.evaluate("Date.now()")
    page.wait_for_timeout(200)
    expect(page.evaluate("Date.now()")).to eq(a)
    page.clock.resume
    page.wait_for_timeout(200)
    expect(page.evaluate("Date.now()")).to be > a
  end

  it "set_fixed_time and set_system_time" do
    page.clock.set_fixed_time("2020-05-05T00:00:00Z")
    page.goto("/page/timer.html")
    expect(iso).to eq("2020-05-05T00:00:00.000Z")
    expect(page.locator("#o")).to have_text("ready")
  end
end

# lab/tests/context.spec.ts
RSpec.describe "lab: context" do
  it "color scheme, locale, timezone and user agent from options" do
    lab(color_scheme: "dark", locale: "de-DE", timezone_id: "Asia/Tokyo", user_agent: "LabAgent/1.0")
    page.goto("/network/headers.html")
    expect(page.evaluate("matchMedia('(prefers-color-scheme: dark)').matches")).to be(true)
    expect(page.evaluate("navigator.language")).to eq("de-DE")
    expect(page.evaluate("(1234.5).toLocaleString()")).to eq("1.234,5")
    expect(page.evaluate("Intl.DateTimeFormat().resolvedOptions().timeZone")).to eq("Asia/Tokyo")
    expect(page.evaluate("new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()")).to eq(9)
    expect(page.evaluate("new Date(2024, 0, 1, 9, 0).toISOString()")).to eq("2024-01-01T00:00:00.000Z")
    expect(page.evaluate("new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()")).to eq(-540)
    expect(page.evaluate("navigator.userAgent")).to eq("LabAgent/1.0")
    sent = page.evaluate("fetch('/api/echo-headers').then(r => r.json())")
    expect(sent["user-agent"]).to eq("LabAgent/1.0")
    expect(sent["accept-language"]).to include("de-DE")
  end

  it "geolocation with a granted permission" do
    lab(geolocation: { latitude: 52.52, longitude: 13.4 }, permissions: ["geolocation"])
    page.goto("/network/headers.html")
    here = "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))"
    expect(page.evaluate(here)).to eq([52.52, 13.4])
    lab.context.set_geolocation({ latitude: 1.0, longitude: 2.0 })
    page.reload
    expect(page.evaluate(here)[0]).to eq(1.0)
  end

  it "set_offline fails requests and flips navigator.onLine" do
    page.goto("/network/fetcher.html")
    lab.context.set_offline(true)
    expect(page.evaluate("navigator.onLine")).to be(false)
    expect(page.evaluate("fetch('/api/items').then(() => 'ok', () => 'failed')")).to eq("failed")
    lab.context.set_offline(false)
    expect(page.evaluate("navigator.onLine")).to be(true)
    expect(page.evaluate("fetch('/api/items').then((r) => r.status)")).to eq(200)
  end

  it "http_credentials answer a basic auth challenge" do
    lab(http_credentials: { username: "lab", password: "secret" })
    page.goto("/basic-auth")
    expect(page.locator("#who")).to have_text("signed in")
  end

  it "java_script_enabled false runs no page script" do
    lab(java_script_enabled: false)
    page.goto("/page/timer.html")
    page.wait_for_timeout(900)
    expect(page.locator("#o")).to have_text("wait")
  end

  it "expose_function on the context reaches its pages" do
    lab.context.expose_function("labAdd") { |a, b| a.to_i + b.to_i }
    page.goto("/network/headers.html")
    expect(page.evaluate("window.labAdd(2, 3)")).to eq(5)
  end

  it "extra_http_headers and has_touch from options" do
    lab(extra_http_headers: { "x-lab" => "ctx" }, has_touch: true)
    page.goto("/network/headers.html")
    sent = page.evaluate("fetch('/api/echo-headers').then(r => r.json())")
    expect(sent["x-lab"]).to eq("ctx")
    expect(page.evaluate("'ontouchstart' in window")).to be(true)
  end

  # --- mobile -----------------------------------------------------------

  it "is_mobile lays a page without a viewport tag out 980 px wide" do
    lab(is_mobile: true, has_touch: true)
    page.set_viewport_size(width: 390, height: 664)
    page.goto("/actions/click.html")
    Testsurfer.expect_poll { page.evaluate("window.innerWidth") }.to_equal(980)
    page.set_content("<meta name=\"viewport\" content=\"width=device-width\"><button onclick=\"this.textContent='hit'\" " \
                     "style=\"margin-left:300px\">go</button>")
    Testsurfer.expect_poll { page.evaluate("window.innerWidth") }.to_equal(390)
    button = page.get_by_role("button")
    button.click
    expect(button).to have_text("hit")
  end

  it "browser version and connection" do
    expect(lab.browser.version).not_to be_empty
    expect(lab.browser).to be_connected
  end
end
