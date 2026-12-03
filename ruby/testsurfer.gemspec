# frozen_string_literal: true

require_relative "lib/testsurfer/version"

Gem::Specification.new do |s|
  s.name = "testsurfer"
  s.version = Testsurfer::VERSION
  s.summary = "End-to-end web tests in Ruby with Playwright's API, on the web view the OS already ships."
  s.description = "Playwright-style locators, actions and web-first assertions for Ruby, plus a Capybara " \
                  "driver for Rails system tests. Tests drive the OS web view (WKWebView, WebKitGTK, WebView2) " \
                  "through a local vibesurfer daemon. No browser download."
  s.authors = ["Frane Bandov"]
  s.email = ["frane.bandov@gmail.com"]
  s.license = "Apache-2.0"
  s.homepage = "https://github.com/frane/testsurfer/tree/main/ruby"
  s.metadata = {
    "source_code_uri" => "https://github.com/frane/testsurfer",
    "documentation_uri" => "https://github.com/frane/testsurfer/blob/main/docs/ruby.md",
    "rubygems_mfa_required" => "true"
  }
  s.required_ruby_version = ">= 3.1"
  s.files = Dir["lib/**/*.rb"] + %w[README.md LICENSE testsurfer.gemspec]
  s.require_paths = ["lib"]
  s.add_dependency "base64", "~> 0.1"
end
