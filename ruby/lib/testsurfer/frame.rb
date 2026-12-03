# frozen_string_literal: true

require "json"

module Testsurfer
  # Locators inside the document of the iframe `owner` matches
  # (Playwright's FrameLocator).
  class FrameLocator
    def initialize(frame)
      @frame = frame
    end

    # The `<iframe>` locator itself.
    def owner
      @frame
    end

    def first
      FrameLocator.new(@frame.first)
    end

    def last
      FrameLocator.new(@frame.last)
    end

    def nth(index)
      FrameLocator.new(@frame.nth(index))
    end

    def locator(selector, **filter)
      inside.locator(selector, **filter)
    end

    # An iframe inside this one.
    def frame_locator(selector)
      FrameLocator.new(inside.locator(selector))
    end

    %i[get_by_role get_by_text get_by_label get_by_placeholder get_by_alt_text get_by_title get_by_test_id].each do |m|
      define_method(m) { |*args, **kw| inside.public_send(m, *args, **kw) }
    end

    private

    def inside
      @frame.content_frame
    end
  end

  # One frame of a page: the main frame or an iframe.
  class Frame
    attr_reader :page, :element, :parent_id, :name, :url

    def initialize(page, element: nil, parent: nil, name: "", url: "", cross_origin: false)
      @page = page
      @element = element
      @parent_id = parent
      @name = name
      @url = url
      @cross_origin = cross_origin
    end

    def main?
      @element.nil?
    end
    alias is_main main?

    def inspect
      "#<Testsurfer::Frame #{url}>"
    end

    # Locators in this frame.
    def locator(selector, **filter)
      return page.locator(selector, **filter) if main?

      Locator.new(page, Chain.new([Step.new(Query.new(:handle, id: @element)), Step.new(Query.new(:frame))]))
             .locator(selector, **filter)
    end

    # The `<iframe>` element of this frame, as a locator (nil for the main frame).
    def frame_element
      main? ? nil : Locator.new(page, Chain.new([Step.new(Query.new(:handle, id: @element))]))
    end

    # Run `expression` (or a function source called with `arg`) in this frame.
    def evaluate(expression, arg: nil)
      return page.evaluate(expression, arg: arg) if main?

      enc = JSON.generate(Serialize.encode(arg))
      if @cross_origin
        page.engine_call("(function(){var v=(#{expression});return typeof v==='function'?v(E.des(#{enc})):v;})()", @url)
      else
        page.engine_call("(function(){var w=E.h(#{@element}).contentWindow;var v=w.eval(#{Serialize.js_string("(#{expression})")});" \
                         "return typeof v==='function'?v(E.des(#{enc})):v;})()")
      end
    end

    # The frame this one sits in, from a frame listing.
    def parent_frame(frames = page.frames)
      return nil if main?
      return frames.find(&:main?) if @parent_id.nil?

      frames.find { |f| f.element == @parent_id }
    end
  end

  class Page
    # Locators inside the iframe `selector` matches.
    def frame_locator(selector)
      FrameLocator.new(locator(selector))
    end

    # The main frame and every iframe, depth first.
    def frames
      out = [main_frame]
      rows = engine_call("E.frames()")
      (rows || []).each do |row|
        next unless row[0].is_a?(Integer)

        out << Frame.new(self, element: row[0], parent: row[1].is_a?(Integer) ? row[1] : nil, name: row[2].to_s,
                               url: row[3].to_s, cross_origin: row[4] == 1)
      end
      out
    end

    # The frame with this name or URL (a string, glob or pattern).
    def frame(name: nil, url: nil)
      matcher = url && UrlMatcher.new(url) { |s| resolve_url(s) }
      frames.find { |f| (name.nil? || f.name == name) && (matcher.nil? || matcher.match?(f.url)) }
    end

    # The main frame.
    def main_frame
      Frame.new(self, url: self.url)
    end

    # Wait until the page has loaded. `goto` already waits; this is for
    # a page that navigated by itself.
    def wait_for_load_state(state = nil, timeout: nil) # rubocop:disable Lint/UnusedMethodArgument
      wait_for_function("document.readyState === 'complete'", timeout: timeout || timeouts.navigation)
      nil
    end
  end

  # A page value held by the test (Playwright's JSHandle). Pass it in an
  # `evaluate` argument to hand the value back to the page.
  class JSHandle
    attr_reader :page, :id, :preview

    def initialize(page, id, preview = "")
      @page = page
      @id = id
      @preview = preview
    end

    # The handle the expression's value (awaited) gets.
    def self.adopt(page, expr)
      v = page.engine_call("E.adoptValue(#{expr})")
      raise UsageError, "evaluateHandle: unexpected reply #{v.inspect}" unless v.is_a?(Hash) && v["id"].is_a?(Integer)

      new(page, v["id"], v["p"].to_s)
    end

    def inspect
      "JSHandle@#{preview}"
    end
    alias to_s inspect

    # Call `function(value, arg)` in the page and return its result.
    def evaluate(function, arg: nil)
      page.engine_call(call(function, arg))
    end

    # Like `evaluate`, keeping the result in the page.
    def evaluate_handle(function, arg: nil)
      JSHandle.adopt(page, call(function, arg))
    end

    # The value, serialized back.
    def json_value
      page.engine_call("E.h(#{id})")
    end

    # A handle to one property of the value.
    def get_property(name)
      JSHandle.adopt(page, "(function(v){return v==null?undefined:v[#{Serialize.js_string(name)}];})(E.h(#{id}))")
    end

    # The value's own properties, as handles by name.
    def get_properties
      rows = page.engine_call("E.props(#{id})") || []
      rows.to_h { |k, hid, _| [k, JSHandle.new(page, hid, k)] }
    end

    # The element this handle holds, as a locator.
    def as_locator
      Locator.new(page, Chain.new([Step.new(Query.new(:handle, id: id))]))
    end

    # This value as an `evaluate` argument (a JSHandle works directly too).
    def as_arg
      { Serialize::HANDLE_KEY => id }
    end

    # Let the page forget the value.
    def dispose
      page.engine_call("E.drop(#{id})")
      nil
    rescue Error
      nil
    end

    private

    def call(function, arg)
      "(#{function})(E.h(#{id}),E.des(#{JSON.generate(Serialize.encode(arg))}))"
    end
  end

  class Page
    # Like `evaluate`, but keeps the result in the page and returns a handle to it.
    def evaluate_handle(expression, arg: nil)
      body = "(function(){var v=(#{expression});return typeof v==='function'?v(E.des(#{JSON.generate(Serialize.encode(arg))})):v;})()"
      JSHandle.adopt(self, body)
    end
  end

  # History moves and URL waits for a page.
  module Navigation
    # How long `go_back` / `go_forward` wait for the URL to change before
    # taking the move for a no-op (nothing in history).
    HISTORY_SETTLE = 2.0
    URL_POLL = 0.05

    module_function

    # A Playwright URL glob as a regular expression source:
    # `**` any characters, `*` any but `/`, `{a,b}` alternatives.
    def glob_to_regex(glob)
      out = +"^"
      chars = glob.chars
      in_group = false
      i = 0
      while i < chars.length
        c = chars[i]
        if c == "\\" && i + 1 < chars.length
          # A backslash makes the next character literal.
          i += 1
          nxt = chars[i]
          out << "\\" if "\\^$.|?+()[]{}*".include?(nxt)
          out << nxt
        elsif c == "*" && chars[i + 1] == "*"
          out << ".*"
          i += 1
          # `**/` also matches nothing, so `**/api` matches `/api`.
          if chars[i + 1] == "/"
            out << "/?"
            i += 1
          end
        elsif c == "*"
          out << "[^/]*"
        elsif c == "{"
          in_group = true
          out << "("
        elsif c == "}" && in_group
          in_group = false
          out << ")"
        elsif c == "," && in_group
          out << "|"
        elsif "\\^$.|?+()[]".include?(c)
          out << "\\" << c
        else
          out << c
        end
        i += 1
      end
      out << "$"
    end

    # A URL matcher as a JavaScript test of `u`: an exact URL, a glob
    # (resolved against the base URL when relative), or a pattern.
    def url_test_js(page, matcher)
      if TextMatch.regex?(matcher)
        s, f = TextMatch.parts(matcher)
        return "new RegExp(#{JSON.generate(s)}, #{JSON.generate(f)}).test(u)"
      end

      pattern = matcher.start_with?("*") || matcher.include?("://") ? matcher : page.resolve_url(matcher)
      return "new RegExp(#{JSON.generate(glob_to_regex(pattern))}).test(u)" if pattern.match?(/[*{]/)

      "u === #{JSON.generate(pattern)}"
    end
  end

  class Page
    # Wait until the URL matches (an exact URL, a `**` glob, or a pattern).
    def wait_for_url(url, timeout: nil, wait_until: nil) # rubocop:disable Lint/UnusedMethodArgument
      matcher = TextMatch.check!(url)
      budget = timeout || timeouts.navigation
      deadline = Testsurfer.now + budget / 1000.0
      script = "(function(){var u=location.href;return [u, #{Navigation.url_test_js(self, matcher)}];})()"
      now = ""
      loop do
        begin
          u, hit = evaluate(script)
          return nil if hit

          now = u
        rescue Error
          nil
        end
        raise TimeoutError, "page.waitForURL: Timeout #{budget}ms exceeded; URL is #{now}" if Testsurfer.now >= deadline

        sleep Navigation::URL_POLL
      end
    end

    # History back; returns once the URL changed (or at once when there is no history).
    def go_back(**)
      history_move(-1)
    end

    def go_forward(**)
      history_move(1)
    end

    # Load the current URL again.
    def reload(**)
      here = evaluate("location.href")
      goto(here)
    end

    private

    def history_move(delta)
      before = evaluate("location.href")
      evaluate("(history.go(#{delta}), 'ok')")
      deadline = Testsurfer.now + Navigation::HISTORY_SETTLE
      while Testsurfer.now < deadline
        sleep Navigation::URL_POLL
        begin
          break if evaluate("location.href") != before
        rescue Error
          nil
        end
      end
      nil
    end
  end
end
