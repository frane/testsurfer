# frozen_string_literal: true

# End-to-end tests for the web, with Playwright's locators, actions and
# web-first assertions, on the web view the OS already ships: WKWebView
# on macOS, WebKitGTK on Linux, WebView2 on Windows. No browser download.
#
# testsurfer drives a local vibesurfer daemon, fetched and started on
# first use. Locators resolve and wait in the daemon, so a test here
# behaves as the same test in testsurfer for Node or Rust.
#
#   Testsurfer.launch(base_url: "http://localhost:3000") do |browser|
#     page = browser.new_page
#     page.goto("/login")
#     page.get_by_label("Email").fill("ada@example.com")
#     page.get_by_role("button", name: "Sign in").click
#     Testsurfer.expect(page.get_by_role("heading", name: "Dashboard")).to_be_visible
#   end
module Testsurfer
end

require "fileutils"
require "monitor"
require "rbconfig"

require_relative "testsurfer/version"
require_relative "testsurfer/errors"
require_relative "testsurfer/sync"
require_relative "testsurfer/wire"
require_relative "testsurfer/daemon"
require_relative "testsurfer/query"
require_relative "testsurfer/serialize"
require_relative "testsurfer/selector"
require_relative "testsurfer/net"
require_relative "testsurfer/events"
require_relative "testsurfer/hooks"
require_relative "testsurfer/page_events"
require_relative "testsurfer/browser"
require_relative "testsurfer/context"
require_relative "testsurfer/page"
require_relative "testsurfer/locator"
require_relative "testsurfer/input"
require_relative "testsurfer/frame"
require_relative "testsurfer/emulation"
require_relative "testsurfer/cookies"
require_relative "testsurfer/storage"
require_relative "testsurfer/api"
require_relative "testsurfer/clock"
require_relative "testsurfer/media"
require_relative "testsurfer/expect"
require_relative "testsurfer/snapshot"
