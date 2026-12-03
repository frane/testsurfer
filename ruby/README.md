# testsurfer for Ruby

**Playwright-style end-to-end tests and Rails system tests in Ruby, with no browser to download.**

Your tests drive the web view the OS already ships (Safari's engine on macOS, WebKitGTK on Linux, WebView2 on Windows) with real native input. The gem has a Capybara driver, so Rails system tests switch with one line.

```ruby
# Gemfile
group :test do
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

```ruby
# test/system/sign_in_test.rb
class SignInTest < ApplicationSystemTestCase
  test "sign in" do
    visit new_session_path
    fill_in "Email", with: "ada@example.com"
    click_on "Sign in"
    assert_text "Dashboard"
  end
end
```

Outside Rails, the same engine has Playwright's API: `page.get_by_role("button", name: "Sign in").click`, locators that wait, and assertions that retry.

[Guide: Rails setup, the Playwright-style API, how it runs](https://github.com/frane/testsurfer/blob/main/docs/ruby.md) · Apache-2.0
