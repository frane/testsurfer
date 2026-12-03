# frozen_string_literal: true

require "json"

module Testsurfer
  # Web-first assertions. Each matcher sends vibesurfer a read and a test
  # (engine/src/expect.ts); the daemon polls until the assertion holds or
  # the expect timeout passes, and a failure prints Playwright's message.
  #
  #   Testsurfer.expect(page.locator("#status")).to_have_text("Saved")
  #   Testsurfer.expect(page.locator("li")).not_to_have_count(0)
  #   Testsurfer.expect(page).to_have_url(/dashboard/)
  #
  # Every `to_*` has a `not_to_*` twin. `timeout:` (ms) overrides the
  # expect timeout; `message:` prints above the failure.
  module Expect
    # What a matcher's header and lines print.
    Spec = Struct.new(:name, :arg, :expected, :expected_label, :received_label) do
      def labels(e, r)
        self.expected_label = e
        self.received_label = r
        self
      end
    end

    # One reading of the page, as a failure prints it.
    Sample = Struct.new(:found, :received, :diff, :log, keyword_init: true)

    module_function

    def show(v)
      v.nil? ? "null" : JSON.generate(v)
    end

    # Playwright's text normalization: zero-width characters out, whitespace collapsed.
    def normalize(s)
      s.to_s.delete("​­").split.join(" ")
    end

    # jest-style diff of two string lists, as Playwright prints array mismatches.
    def array_diff(expected, received, matched)
      lines = []
      minus = 0
      plus = 0
      [expected.length, received.length].max.times do |i|
        e = i < expected.length ? TextMatch.show(expected[i]) : nil
        r = i < received.length ? JSON.generate(received[i]) : nil
        if e && r && matched[i]
          lines << "    #{r},"
          next
        end
        if e
          lines << "-   #{e},"
          minus += 1
        end
        if r
          lines << "+   #{r},"
          plus += 1
        end
      end
      (["- Expected  - #{minus}", "+ Received  + #{plus}", "", "  Array ["] + lines + ["  ]"]).join("\n")
    end

    # An array matcher's printed result: a diff, or plain lines when negated.
    def array_out(expected, received, matched, negated)
      return Sample.new(found: true, received: JSON.generate(received)) if negated

      Sample.new(found: true, diff: array_diff(expected, received, matched))
    end

    def resolved_log(n)
      ["locator resolved to #{n} element#{n == 1 ? '' : 's'}"]
    end

    def list_json(items)
      JSON.generate(items.map { |t| TextMatch.regex?(t) ? TextMatch.literal(t) : t })
    end

    # The failure message, in Playwright's layout.
    def render(subject, locator, spec, negated, timeout, last, error, custom)
      ms = timeout
      out = []
      if custom
        out << custom
        out << ""
      end
      out << "expect(#{subject}).#{negated ? 'not.' : ''}#{spec.name}(#{spec.arg}) failed"
      out << ""
      expected = "#{negated && !spec.expected.start_with?('predicate to') ? 'not ' : ''}#{spec.expected}"
      loc = locator ? [["Locator", locator]] : []
      if error
        loc.each { |k, v| out << "#{k}: #{v}" }
        out << "Expected: #{expected}"
        out << error
      elsif last.nil? || !last.found
        loc.each { |k, v| out << "#{k}: #{v}" }
        out << "Expected: #{expected}"
        out << "Timeout: #{ms}ms"
        out << "Error: element(s) not found"
      elsif last.diff
        loc.each { |k, v| out << "#{k}: #{v}" }
        out << "Timeout: #{ms}ms"
        out << last.diff
      else
        received = last.received.to_s
        el = spec.expected_label || "Expected"
        rl = spec.received_label || "Received"
        if el == "Expected" && rl == "Received"
          loc.each { |k, v| out << "#{k}:  #{v}" }
          out << "Expected: #{expected}"
          out << "Received: #{received}"
          out << "Timeout:  #{ms}ms"
        else
          # Playwright aligns the two values, except in a negated message.
          w = negated ? 0 : [el.length, rl.length].max + 2
          loc.each { |k, v| out << "#{k}: #{v}" }
          label = ->(l) { w.positive? ? "#{l}:".ljust(w) : "#{l}: " }
          out << "#{label.(el)}#{expected}"
          out << "#{label.(rl)}#{received}"
          out << "Timeout: #{ms}ms"
        end
      end
      log = ["Expect \"#{negated ? 'not ' : ''}#{spec.name}\" with timeout #{ms}ms"]
      log << "waiting for #{locator}" if locator
      log.concat(last.log) if last&.log
      if last && error.nil? && last.found && last.diff.nil? && last.received
        r = last.received
        v = r.start_with?('"', "[", "{") ? r : JSON.generate(r)
        log << "  - unexpected value #{v}"
      end
      out << ""
      out << "Call log:"
      log.each { |l| out << (l.start_with?("  ") ? "  #{l}" : "  - #{l}") }
      out << ""
      out.join("\n")
    end

    # An error during an assertion as one "Error: ..." line, and whether it is fatal.
    def error_line(e)
      fatal = e.is_a?(StrictModeError) || e.message.start_with?("Error: ")
      msg = e.message.sub(/\n+\z/, "")
      # "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
      i = msg.index(": Error: ")
      bare = i && !msg[0...i].include?(" ") ? msg[(i + 2)..] : msg
      return [bare, fatal] if bare.start_with?("Error: ")

      j = bare.index(": ")
      stripped = j && !bare[0...j].include?(" ") ? bare[(j + 2)..] : bare
      ["Error: #{stripped}", fatal]
    end

    # A page expression yielding `[value, matches]` for `value_expr`
    # against `want`: whitespace-normalized when `normalized`, a pattern
    # tested as a JavaScript regular expression.
    def page_test(value_expr, want, normalized)
      norm = "(function(s){return String(s).replace(/[\\u200b\\u00ad]/g,'').trim().replace(/\\s+/g,' ');})"
      test = if TextMatch.regex?(want)
               s, f = TextMatch.parts(want)
               "new RegExp(#{JSON.generate(s)}, #{JSON.generate(f)}).test(v)"
             elsif normalized
               "#{norm}(v) === #{norm}(#{JSON.generate(want)})"
             else
               "v === #{JSON.generate(want)}"
             end
      "(function(){var v=#{value_expr};return [v, #{test}];})()"
    end
  end

  # Adds a `not_to_x` for every `to_x`.
  module Negatable
    def self.included(base)
      base.extend(ClassMethods)
    end

    module ClassMethods
      def method_added(name)
        super
        s = name.to_s
        return unless s.start_with?("to_") && !method_defined?("not_#{s}")

        define_method("not_#{s}") { |*a, **k, &b| self.not.public_send(name, *a, **k, &b) }
      end
    end
  end

  # Assertions on a locator; see `Testsurfer.expect`.
  class LocatorAssertions
    include Negatable

    attr_reader :locator, :negated

    def initialize(locator, negated: false, timeout: nil, message: nil)
      @locator = locator
      @negated = negated
      @timeout = timeout
      @message = message
    end

    # The opposite assertion.
    def not
      LocatorAssertions.new(locator, negated: !negated, timeout: @timeout, message: @message)
    end

    # Poll this long (ms) instead of the expect timeout.
    def with_timeout(ms)
      LocatorAssertions.new(locator, negated: negated, timeout: ms, message: @message)
    end

    # A message printed above the failure.
    def with_message(message)
      LocatorAssertions.new(locator, negated: negated, timeout: @timeout, message: message)
    end

    def budget
      @timeout || locator.page.timeouts.expect
    end

    def to_be_visible(visible: true, timeout: nil)
      return opts(timeout).not.to_be_visible if visible == false

      spec = Expect::Spec.new("toBeVisible", "", "visible")
      c = { read: { "op" => "visible" }, test: { "t" => "eq", "v" => true }, missing_ok: negated }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: s["found"], received: s["r"] == true ? "visible" : "hidden") }
    end

    def to_be_hidden(timeout: nil)
      spec = Expect::Spec.new("toBeHidden", "", "hidden")
      c = { read: { "op" => "visible" }, test: { "t" => "eq", "v" => false }, missing_ok: !negated }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: s["found"], received: s["r"] == true ? "visible" : "hidden") }
    end

    def to_be_attached(attached: true, timeout: nil)
      return opts(timeout).not.to_be_attached if attached == false

      spec = Expect::Spec.new("toBeAttached", "", "attached")
      c = { read: { "op" => "count", "many" => true }, test: { "t" => "attached", "v" => true }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: (s["n"] || 0).positive? ? "attached" : "detached") }
    end

    def to_be_checked(checked: true, timeout: nil)
      word = ->(v) { v ? "checked" : "unchecked" }
      spec = Expect::Spec.new("toBeChecked", checked ? "" : "{ checked: false }", word.(checked))
      c = { read: { "op" => "checkedMixed" }, test: { "t" => "checked", "want" => checked }, missing_ok: false }
      check(spec, c, timeout) do |s|
        r = s["r"]
        v = r.is_a?(Hash) ? r["c"] : nil
        [true, false].include?(v) ? Expect::Sample.new(found: true, received: word.(v)) : Expect::Sample.new(found: false)
      end
    end

    def to_be_unchecked(timeout: nil)
      to_be_checked(checked: false, timeout: timeout)
    end

    def to_be_disabled(timeout: nil)
      state("toBeDisabled", "disabled", "enabled", "disabled", true, timeout)
    end

    def to_be_enabled(enabled: true, timeout: nil)
      return opts(timeout).not.to_be_enabled if enabled == false

      state("toBeEnabled", "disabled", "enabled", "disabled", false, timeout)
    end

    def to_be_editable(editable: true, timeout: nil)
      return opts(timeout).not.to_be_editable if editable == false

      state("toBeEditable", "editable", "readOnly", "editable", true, timeout)
    end

    def to_be_focused(timeout: nil)
      state("toBeFocused", "focused", "inactive", "focused", true, timeout)
    end

    def to_be_empty(timeout: nil)
      state("toBeEmpty", "empty", "notEmpty", "empty", true, timeout)
    end

    # The element intersects the viewport (by at least `ratio` when given).
    def to_be_in_viewport(ratio: nil, timeout: nil)
      spec = Expect::Spec.new("toBeInViewport", ratio ? "{ ratio: #{ratio} }" : "", "in viewport")
      c = { read: { "op" => "inViewport" }, test: { "t" => "ratio", "min" => ratio }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: "viewport ratio #{s['r'].is_a?(Numeric) ? s['r'] : 0.0}") }
    end

    # The element's text equals `expected` (whitespace-normalized) or
    # matches the pattern. An Array checks the matches' texts in order.
    def to_have_text(expected, ignore_case: nil, use_inner_text: false, timeout: nil)
      return texts("toHaveText", expected, false, ignore_case, use_inner_text, timeout) if expected.is_a?(Array)

      text("toHaveText", TextMatch.check!(expected), false, ignore_case, use_inner_text, timeout)
    end

    # The element's text contains `expected` or matches the pattern. An
    # Array finds each in order among the matches' texts.
    def to_contain_text(expected, ignore_case: nil, use_inner_text: false, timeout: nil)
      return texts("toContainText", expected, true, ignore_case, use_inner_text, timeout) if expected.is_a?(Array)

      text("toContainText", TextMatch.check!(expected), true, ignore_case, use_inner_text, timeout)
    end

    # The field's value equals `expected` exactly, or matches the pattern.
    def to_have_value(expected, timeout: nil)
      expected = TextMatch.check!(expected)
      spec = Expect::Spec.new("toHaveValue", "expected", TextMatch.show(expected))
      c = { read: { "op" => "value" }, test: { "t" => "text", "e" => TextMatch.wire_plain(expected), "normalize" => false }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    # A multi-select's selected values.
    def to_have_values(expected, timeout: nil)
      expected = expected.map { |e| TextMatch.check!(e) }
      spec = Expect::Spec.new("toHaveValues", "expected", Expect.list_json(expected))
      c = { read: { "op" => "values" }, test: { "t" => "texts", "e" => expected.map { |e| TextMatch.wire_plain(e) }, "normalize" => false },
            missing_ok: false }
      neg = negated
      check(spec, c, timeout) do |s|
        v = s["r"].is_a?(Array) ? s["r"].map(&:to_s) : []
        # A one-element read carries no per-item matches; compare as shown.
        m = v.each_with_index.map { |x, i| i < expected.length && !TextMatch.regex?(expected[i]) && expected[i] == x }
        Expect.array_out(expected, v, m, neg)
      end
    end

    # The attribute is present, and with `value`, equals it or matches the pattern.
    def to_have_attribute(name, value = nil, timeout: nil)
      value = TextMatch.check!(value) unless value.nil?
      spec = if value.nil?
               Expect::Spec.new("toHaveAttribute", "expected", "have attribute")
             elsif TextMatch.regex?(value)
               Expect::Spec.new("toHaveAttribute", "expected", TextMatch.show(value)).labels("Expected pattern", "Received string")
             else
               Expect::Spec.new("toHaveAttribute", "expected", TextMatch.show(value))
             end
      test = { "t" => "attr", "normalize" => false }
      test["e"] = TextMatch.wire_plain(value) unless value.nil?
      c = { read: { "op" => "attr", "args" => { "name" => name } }, test: test, missing_ok: false }
      check(spec, c, timeout) do |s|
        r = s["r"]
        received = if value.nil? then r.is_a?(String) ? "have attribute" : "not have attribute"
                   elsif !r.is_a?(String)
                     # null and "" print alike, so say that instead of a confusing "null".
                     if TextMatch.regex?(value) then '""'
                     elsif value.empty? then "serializes to the same string"
                     else "null"
                     end
                   else JSON.generate(r)
                   end
        Expect::Sample.new(found: true, received: received)
      end
    end

    # The class attribute equals `expected` (whitespace-normalized) or
    # matches the pattern. An Array checks each match's class in order.
    def to_have_class(expected, timeout: nil)
      expected = TextMatch.check!(expected)
      spec = Expect::Spec.new("toHaveClass", "expected", TextMatch.show(expected))
      spec.labels("Expected pattern", "Received string") if TextMatch.regex?(expected)
      c = { read: { "op" => "attr", "args" => { "name" => "class" } }, test: { "t" => "text", "e" => TextMatch.wire_plain(expected) }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: JSON.generate(s["r"].is_a?(String) ? s["r"] : "")) }
    end

    # Every class in `expected` (space-separated) is present.
    def to_contain_class(expected, timeout: nil)
      spec = Expect::Spec.new("toContainClass", "expected", JSON.generate(expected)).labels("Expected", "Received")
      c = { read: { "op" => "attr", "args" => { "name" => "class" } }, test: { "t" => "classes", "e" => expected }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: JSON.generate(s["r"].is_a?(String) ? s["r"] : "")) }
    end

    def to_have_id(expected, timeout: nil)
      expected = TextMatch.check!(expected)
      spec = Expect::Spec.new("toHaveId", "expected", TextMatch.show(expected))
      c = { read: { "op" => "attr", "args" => { "name" => "id" } },
            test: { "t" => "text", "e" => TextMatch.wire_plain(expected), "normalize" => false }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: JSON.generate(s["r"].is_a?(String) ? s["r"] : "")) }
    end

    # A computed style property equals `value` or matches the pattern.
    def to_have_css(name, value, timeout: nil)
      value = TextMatch.check!(value)
      spec = Expect::Spec.new("toHaveCSS", "expected", TextMatch.show(value))
      c = { read: { "op" => "css", "args" => { "name" => name } },
            test: { "t" => "text", "e" => TextMatch.wire_plain(value), "normalize" => false }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    # A JavaScript property of the element equals `value` (deeply).
    def to_have_js_property(name, value, timeout: nil)
      spec = Expect::Spec.new("toHaveJSProperty", "expected", Expect.show(value))
      c = { read: { "op" => "prop", "args" => { "name" => name } }, test: { "t" => "eq", "v" => Serialize.encode(value), "ser" => true },
            missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    def to_have_role(role, timeout: nil)
      spec = Expect::Spec.new("toHaveRole", "expected", JSON.generate(role.to_s))
      c = { read: { "op" => "role" }, test: { "t" => "eq", "v" => role.to_s }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    def to_have_accessible_name(name, timeout: nil)
      name = TextMatch.check!(name)
      spec = Expect::Spec.new("toHaveAccessibleName", "expected", TextMatch.show(name))
      c = { read: { "op" => "name" }, test: { "t" => "text", "e" => TextMatch.wire_plain(name) }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    def to_have_accessible_description(description, timeout: nil)
      description = TextMatch.check!(description)
      spec = Expect::Spec.new("toHaveAccessibleDescription", "expected", TextMatch.show(description))
      c = { read: { "op" => "description" }, test: { "t" => "text", "e" => TextMatch.wire_plain(description) }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: Expect.show(s["r"])) }
    end

    # The locator matches `count` elements.
    def to_have_count(count, timeout: nil)
      spec = Expect::Spec.new("toHaveCount", "expected", count.to_s)
      c = { read: { "op" => "count", "many" => true }, test: { "t" => "count", "v" => count }, missing_ok: false }
      check(spec, c, timeout) do |s|
        n = s["r"].is_a?(Integer) ? s["r"] : 0
        Expect::Sample.new(found: true, received: n.to_s, log: Expect.resolved_log(n))
      end
    end

    # The element's accessibility subtree matches `template` (one
    # `- role "name"` line per node, children indented under a colon).
    def to_match_aria_snapshot(template, timeout: nil)
      b = timeout || budget
      got = Aria.call(locator.page, scope: locator, template: template, timeout: negated ? 0 : b)
      pass = got[:matched] == true
      return nil if pass != negated

      received = got[:found] ? "\n#{got[:text]}" : "<element(s) not found>"
      raise AssertionError,
            "expect(locator).#{negated ? 'not.' : ''}toMatchAriaSnapshot(expected) failed\n\nLocator: #{locator}\n" \
            "Expected: \n#{template.strip}\nReceived: #{received}\nTimeout: #{b}ms\n"
    end

    # The element looks like its baseline `name` (see Snapshot).
    def to_have_screenshot(name, timeout: nil, **options)
      raise UsageError, "toHaveScreenshot cannot be negated" if negated

      Snapshot.assert_screenshot(locator.to_s, name, options, timeout || budget) { locator.screenshot }
    end

    private

    def opts(timeout)
      timeout ? with_timeout(timeout) : self
    end

    def fail_with(spec, last, error, timeout)
      msg = Expect.render("locator", locator.to_s, spec, negated, timeout || budget, last, error, @message)
      AssertionError.new(msg)
    end

    # Send the check, let the daemon poll it, and render a failure.
    def check(spec, c, timeout)
      b = timeout || budget
      deadline = Testsurfer.now + b / 1000.0
      args = { "read" => c[:read], "test" => c[:test], "missingOk" => c[:missing_ok], "not" => negated }
      begin
        req = locator.request("expect", args)
        req[:many] = true
      rescue Error => e
        raise fail_with(spec, nil, Expect.error_line(e)[0], b)
      end
      loop do
        left = [((deadline - Testsurfer.now) * 1000).round, 1].max
        begin
          r = locator.page.locate_waiting(req, left)
        rescue Error => e
          line, fatal = Expect.error_line(e)
          raise fail_with(spec, nil, line, b) if fatal || Testsurfer.now >= deadline

          # Not fatal (a navigation under the call): wait on.
          sleep 0.05
          next
        end
        return nil if r["k"] == "ok"

        if r["k"] == "strict"
          line, = Expect.error_line(locator.strict_error("expect.#{spec.name}", r))
          raise fail_with(spec, nil, line, b)
        end
        s = r["sample"].is_a?(Hash) ? r["sample"] : {}
        raise fail_with(spec, Expect::Sample.new(found: false), nil, b) if !s["found"] && !s["missingOk"]

        out = yield(s)
        out.log = ["locator resolved to #{s['p']}"] if out.log.nil? && s["p"]
        raise fail_with(spec, out, nil, b)
      end
    end

    # A boolean element state: passes when `op` reads `want`.
    def state(name, yes, no, op, want, timeout)
      spec = Expect::Spec.new(name, "", want ? yes : no)
      c = { read: { "op" => op }, test: { "t" => "eq", "v" => want }, missing_ok: false }
      check(spec, c, timeout) { |s| Expect::Sample.new(found: true, received: s["r"] == true ? yes : no) }
    end

    def text(name, expected, substring, ignore_case, inner, timeout)
      spec = Expect::Spec.new(name, "expected", TextMatch.show(expected))
      if TextMatch.regex?(expected)
        spec.labels("Expected pattern", "Received string")
      elsif substring
        spec.labels("Expected substring", "Received string")
      end
      is_re = TextMatch.regex?(expected)
      c = { read: { "op" => inner ? "innerText" : "elText" },
            test: { "t" => "text", "e" => TextMatch.wire_plain(expected), "substring" => substring, "ignoreCase" => ignore_case },
            missing_ok: false }
      check(spec, c, timeout) do |s|
        t = s["r"].is_a?(String) ? s["r"] : ""
        Expect::Sample.new(found: true, received: JSON.generate(is_re ? t : Expect.normalize(t)))
      end
    end

    def texts(name, expected, substring, ignore_case, inner, timeout)
      expected = expected.map { |e| TextMatch.check!(e) }
      spec = Expect::Spec.new(name, "expected", Expect.list_json(expected))
      c = { read: { "op" => inner ? "innerTexts" : "elTexts", "many" => true },
            test: { "t" => "texts", "e" => expected.map { |e| TextMatch.wire_plain(e) }, "substring" => substring, "ignoreCase" => ignore_case },
            missing_ok: false }
      neg = negated
      check(spec, c, timeout) do |s|
        t = s["r"].is_a?(Array) ? s["r"].map(&:to_s) : []
        out = Expect.array_out(expected, t, s["m"].is_a?(Array) ? s["m"] : [], neg)
        out.log = Expect.resolved_log(t.length)
        out
      end
    end
  end

  # Assertions on a page; see `Testsurfer.expect`.
  class PageAssertions
    include Negatable

    BACKOFF = [0, 20, 50, 100, 100, 250].freeze

    attr_reader :page, :negated

    def initialize(page, negated: false, timeout: nil)
      @page = page
      @negated = negated
      @timeout = timeout
    end

    def not
      PageAssertions.new(page, negated: !negated, timeout: @timeout)
    end

    def with_timeout(ms)
      PageAssertions.new(page, negated: negated, timeout: ms)
    end

    def budget
      @timeout || page.timeouts.expect
    end

    # The page URL equals `expected` (resolved against the base URL) or matches the pattern.
    def to_have_url(expected, timeout: nil, ignore_case: nil) # rubocop:disable Lint/UnusedMethodArgument
      expected = TextMatch.check!(expected)
      expected = page.resolve_url(expected) unless TextMatch.regex?(expected)
      poll(Expect::Spec.new("toHaveURL", "expected", TextMatch.show(expected)), Expect.page_test("location.href", expected, false), timeout)
    end

    # The document title equals `expected` (whitespace-normalized) or matches the pattern.
    def to_have_title(expected, timeout: nil)
      expected = TextMatch.check!(expected)
      poll(Expect::Spec.new("toHaveTitle", "expected", TextMatch.show(expected)), Expect.page_test("document.title", expected, true), timeout)
    end

    # The page looks like its baseline `name` (see Snapshot).
    def to_have_screenshot(name, timeout: nil, full_page: false, **options)
      raise UsageError, "toHaveScreenshot cannot be negated" if negated

      Snapshot.assert_screenshot("page", name, options, timeout || budget) { page.screenshot(full_page: full_page) }
    end

    private

    # Poll `expr` (a page expression yielding `[value, pass]`) until it
    # passes, or fails when negated. The test runs in the page, so a
    # pattern is a JavaScript regular expression, as everywhere else.
    def poll(spec, expr, timeout)
      b = timeout || budget
      deadline = Testsurfer.now + b / 1000.0
      last = nil
      attempt = 0
      loop do
        begin
          v, pass = page.evaluate(expr)
          return nil if pass != negated

          last = v
        rescue Error
          nil
        end
        break if Testsurfer.now >= deadline

        sleep BACKOFF[[attempt, BACKOFF.length - 1].min] / 1000.0
        attempt += 1
      end
      sample = last.nil? ? nil : Expect::Sample.new(found: true, received: JSON.generate(last.to_s))
      raise AssertionError, Expect.render("page", nil, spec, negated, b, sample, nil, nil)
    end
  end

  # A value assertion that polls, as Playwright's `expect.poll`:
  # `Testsurfer.expect_poll { page.title }.to_equal("Done")`.
  class Poll
    include Negatable

    def initialize(timeout: 5000, intervals: [100, 250, 500, 1000], negated: false, &read)
      @read = read
      @timeout = timeout
      @intervals = intervals.empty? ? [100, 250, 500, 1000] : intervals
      @negated = negated
    end

    def not
      Poll.new(timeout: @timeout, intervals: @intervals, negated: !@negated, &@read)
    end

    # Wait until the value equals `want`.
    def to_equal(want)
      wait("toEqual", want) { |v| v == want }
    end
    alias to_eq to_equal
    alias to_be to_equal

    # Wait until the block accepts the value.
    def to_satisfy(&test)
      wait("toSatisfy", "a value the block accepts") { |v| test.call(v) }
    end

    private

    def wait(_name, want)
      deadline = Testsurfer.now + @timeout / 1000.0
      last = nil
      attempt = 0
      loop do
        begin
          v = @read.call
          return nil if (yield v) != @negated

          last = [:ok, v]
        rescue StandardError => e
          raise if e.is_a?(NoMethodError) || e.is_a?(NameError)

          last = [:err, e]
        end
        break if Testsurfer.now >= deadline

        sleep @intervals[[attempt, @intervals.length - 1].min] / 1000.0
        attempt += 1
      end
      received = if last.nil? then "nothing"
                 elsif last[0] == :ok then last[1].inspect
                 else "error: #{last[1].message}"
                 end
      raise AssertionError,
            "expect.poll: Timeout #{@timeout}ms exceeded.\n\nExpected: #{@negated ? 'not ' : ''}#{want.inspect}\nReceived: #{received}\n"
    end
  end

  module_function

  # Assertions on a Locator or a Page.
  def expect(target, timeout: nil, message: nil)
    case target
    when Locator then LocatorAssertions.new(target, timeout: timeout, message: message)
    when Page then PageAssertions.new(target, timeout: timeout)
    else raise UsageError, "expect: needs a Locator or a Page, got #{target.class}"
    end
  end

  # Poll the block until its value passes; see Poll.
  def expect_poll(timeout: 5000, intervals: [100, 250, 500, 1000], &read)
    Poll.new(timeout: timeout, intervals: intervals, &read)
  end
end
