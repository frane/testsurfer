# testsurfer for Ruby

The `testsurfer` gem has two layers. The client is Playwright's API in Ruby: locators that wait, actions with native input, and web-first assertions. The Capybara driver puts the same engine under Capybara, so Rails system tests and Capybara specs run on it unchanged.

## How it runs

Tests drive a [vibesurfer](https://github.com/frane/vibesurfer) daemon. The gem uses the `vs` binary that `TESTSURFER_VS` names, else `vs` on the PATH, else the release it pins (0.3.5), which it fetches into `~/.vibesurfer/bin/0.3.5/` on first use and checks against the release's checksums. `vs status` starts the daemon when none runs. Locators resolve, wait and assert inside the daemon, in the same code testsurfer for Node and Rust use, so a test behaves the same in all three.

The gem needs Ruby 3.1 or newer and nothing outside the standard library at runtime (`base64` is a gem from Ruby 3.4 on). Pages render in the OS web view: WKWebView on macOS, WebKitGTK on Linux, WebView2 on Windows.

## Rails system tests

Add the gem to the test group and point the system test case at the driver:

```ruby
# Gemfile
group :test do
  gem "capybara"
  gem "testsurfer"
end
```

```ruby
# test/application_system_test_case.rb
require "test_helper"
require "testsurfer/capybara"

class ApplicationSystemTestCase < ActionDispatch::SystemTestCase
  driven_by :testsurfer
end
```

`require "testsurfer/capybara"` registers the `:testsurfer` driver. Rails only switches Capybara to it, so `screen_size:` and `options:` of `driven_by` do not reach it. To size the window or set context options, register a driver of your own and drive by that name:

```ruby
Capybara.register_driver(:testsurfer_mobile) do |app|
  Testsurfer::Capybara::Driver.new(app, viewport: { width: 390, height: 844 },
                                        context: { is_mobile: true, has_touch: true, locale: "de-DE" })
end

class MobileSystemTestCase < ActionDispatch::SystemTestCase
  driven_by :testsurfer_mobile
end
```

The launch keywords are those of `Testsurfer.launch` (below); `context:` takes the `new_context` keywords. With RSpec, set `driven_by :testsurfer` in a `before(type: :system)` hook, or `Capybara.default_driver = :testsurfer` (or `javascript_driver`) in a plain Capybara suite.

What Capybara's own tests expect of a driver, this one does: finding by CSS and XPath, clicks with modifiers and offsets, `fill_in` with typed keys, `select`, `check`, `attach_file`, `send_keys`, hover, pointer drags, frames (`within_frame`), windows (`within_window`, `switch_to_window`, new windows and popups), `accept_alert`, `accept_confirm`, `accept_prompt` and the `dismiss_*` forms, `execute_script`, `evaluate_script` and `evaluate_async_script` (elements in and out), screenshots, `status_code` and `response_headers`, `reset_session!`, and files a page downloads, which land in `Capybara.save_path`. Each test session starts with no cookies or storage from the one before.

Node actions wait for their element to be visible, enabled and uncovered, as the client's locators do, up to Capybara's `default_max_wait_time` (at least a second). A node whose page has navigated away raises an error Capybara knows to retry.

## The client

```ruby
require "testsurfer"

Testsurfer.launch(base_url: "http://localhost:3000") do |browser|
  page = browser.new_page
  page.goto("/login")
  page.get_by_label("Email").fill("ada@example.com")
  page.get_by_role("button", name: "Sign in").click
  Testsurfer.expect(page.get_by_role("heading", name: "Dashboard")).to_be_visible
end
```

Names are Playwright's in snake case, as in playwright-ruby-client: `page.get_by_role`, `locator.press_sequentially`, `page.expect_popup { ... }`. Options are keywords, and every timeout is in milliseconds. `Testsurfer.launch` takes `base_url:`, `timeout:` (actions, default 10000), `expect_timeout:` (5000), `navigation_timeout:` (30000), `viewport: { width:, height: }` (1280 by 720), `device_scale_factor:`, `test_id_attribute:` and `input_mode:` (`"robotic"`, or `"human"` for flows that score input). `browser.new_context` takes Playwright's context options: `locale:`, `timezone_id:`, `color_scheme:`, `user_agent:`, `geolocation:`, `permissions:`, `offline:`, `extra_http_headers:`, `http_credentials:`, `is_mobile:`, `has_touch:`, `java_script_enabled:`, `storage_state:`, `record_video_dir:`, `record_har_path:` and the rest.

A pattern can be a Ruby `Regexp` or `Testsurfer.re(source, flags)`. Patterns run in the page as JavaScript regular expressions, so write them in the syntax both share; `i` and `m` become `i` and `s`.

Events that an action causes are waited for with a block, so none slips by:

```ruby
popup = page.expect_popup { page.get_by_role("link", name: "Help").click }
download = page.expect_download { page.get_by_text("Export").click }
response = page.expect_response("**/api/items") { page.get_by_role("button", name: "Load").click }
```

Handlers take blocks: `page.route("**/api/**") { |route, request| route.fulfill(json: { items: [] }) }`, `page.on("console") { |msg| ... }`, `page.once("dialog") { |d| d.accept("Ada") }`, `page.expose_function("double") { |n| n * 2 }`, `page.route_web_socket("**/ws") { |ws| ws.on_message { |m| ws.send(m.text.upcase) } }`.

## Assertions

`Testsurfer.expect(locator)` and `Testsurfer.expect(page)` poll in the daemon until the assertion holds, then fail with Playwright's message. Every `to_*` has a `not_to_*` twin, and each takes `timeout:`.

```ruby
Testsurfer.expect(page.locator("#status")).to_have_text("Saved")
Testsurfer.expect(page.get_by_role("listitem")).to_have_count(3)
Testsurfer.expect(page).to_have_url(/dashboard/)
Testsurfer.expect_poll { page.title }.to_equal("Done")
```

With RSpec, `require "testsurfer/rspec"` and include `Testsurfer::RSpec::Matchers` for `expect(locator).to have_text("Saved")`, `not_to be_visible`, `have_count`, `have_url` and the rest. On anything but a locator or a page, `be_*` and `have_*` fall back to RSpec's own predicate matchers.

## Screenshot assertions

`Testsurfer.expect(locator).to_have_screenshot("name.png", max_diff_pixels: 10)` and the page form compare against a baseline; `Testsurfer.match_snapshot(bytes, "name.png")` does the same for bytes. Images compare pixel by pixel (`threshold:`, `max_diff_pixels:`, `max_diff_pixel_ratio:`); anything else compares byte for byte.

Baselines live in `spec/snapshots/<name>-<platform>.png` under the working directory; set `TESTSURFER_SNAPSHOT_DIR` to keep them elsewhere. A missing baseline is written and the test fails, so you check it in. `TESTSURFER_UPDATE_SNAPSHOTS=1` rewrites every baseline. A failing comparison leaves `-actual.png` and `-diff.png` in `tmp/testsurfer-results`, or in `TESTSURFER_OUTPUT_DIR` if set.

## Evidence

The gem runs the same [lab](../lab) as the Node package and the Rust crate: 123 small pages, each with a Playwright test, ported case by case to RSpec. The driver runs Capybara's shared driver suite (`Capybara::SpecHelper.run_specs`, 1532 examples). To run them yourself:

```sh
cd ruby
bundle config set --local path vendor/bundle
bundle install
bundle exec rspec spec/unit spec/lab
bundle exec rspec spec/capybara
```
