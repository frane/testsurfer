# frozen_string_literal: true

require "base64"
require "json"
require "tmpdir"
require "fileutils"

module Testsurfer
  # Files for `set_input_files`, `drop` and `FileChooser#set_files`: paths
  # (String or Pathname), or hashes { name:, mime_type:, buffer: }.
  module InputFiles
    MIME = {
      "txt" => "text/plain", "html" => "text/html", "htm" => "text/html", "css" => "text/css",
      "js" => "text/javascript", "json" => "application/json", "png" => "image/png",
      "jpg" => "image/jpeg", "jpeg" => "image/jpeg", "gif" => "image/gif", "svg" => "image/svg+xml",
      "pdf" => "application/pdf", "webp" => "image/webp", "csv" => "text/csv", "zip" => "application/zip"
    }.freeze

    module_function

    # MIME type by file extension, as Playwright guesses it for a path.
    def mime_of(path)
      MIME.fetch(File.extname(path.to_s).delete_prefix(".").downcase, "application/octet-stream")
    end

    def list(files)
      files.is_a?(Array) ? files : [files]
    end

    def buffer?(f)
      f.is_a?(Hash)
    end

    # Each file as { name:, mime:, given_mime:, bytes:, b64:, path: }.
    def read(files, api)
      list(files).map do |f|
        if buffer?(f)
          h = f.transform_keys(&:to_sym)
          mime = (h[:mime_type] || h[:mimeType]).to_s
          bytes = h[:buffer].to_s.b
          { name: h[:name].to_s, mime: mime, given_mime: mime, bytes: bytes, b64: Base64.strict_encode64(bytes), path: nil }
        else
          p = f.to_s
          bytes = begin
            File.binread(p)
          rescue SystemCallError => e
            raise UsageError, "#{api}: #{p}: #{e.message}"
          end
          { name: File.basename(p), mime: mime_of(p), given_mime: "", bytes: bytes, b64: Base64.strict_encode64(bytes), path: p }
        end
      end
    end
  end

  # A set of elements a chain of queries finds. Lazy: each action and
  # read resolves the chain again in the page, so locators survive
  # re-renders and navigations. One-element operations are strict: more
  # than one match fails unless `first`, `last` or `nth` picks one.
  # Actions wait, in the daemon, until the element is attached, visible,
  # enabled and not covered, then act with trusted native input.
  class Locator
    attr_reader :page, :chain

    def initialize(page, chain, description = nil)
      @page = page
      @chain = chain
      @description = description
    end

    # The locator in Playwright's notation, as error messages print it.
    def to_s
      @description || chain.describe
    end

    def inspect
      "#<Testsurfer::Locator #{self}>"
    end

    # The same locator, printed as `description` in messages.
    def describe(description)
      Locator.new(page, chain, description)
    end

    # --- narrowing ------------------------------------------------------

    def first
      nth(0)
    end

    def last
      nth(-1)
    end

    # The match at `index`; negative counts from the end.
    def nth(index)
      with(chain.with_last { |s| s.index = index })
    end

    # Only the matches that pass: has_text:, has_not_text:, has: (a
    # locator), has_not:, visible:.
    def filter(**opts)
      f = Filter.new(**opts)
      with(chain.with_last { |s| s.filters << f })
    end

    # Matches of both this and `other`.
    def and(other)
      with(Chain.of(Query.new(:and, l: chain, r: other.chain)))
    end

    # Matches of this or `other`.
    def or(other)
      with(Chain.of(Query.new(:or, l: chain, r: other.chain)))
    end

    # Elements inside this one's matches that `selector` (a string or a
    # Locator) finds, optionally filtered.
    def locator(selector, **filter)
      l = selector.is_a?(Locator) ? with(chain.then_all(selector.chain)) : with(chain.then_all(Selector.steps(selector)))
      filter.empty? ? l : l.filter(**filter)
    end

    # The document of the iframe this locator matches.
    def content_frame
      with(chain.then(Step.new(Query.new(:frame))))
    end

    # Locators inside the iframe this locator's `selector` matches.
    def frame_locator(selector)
      FrameLocator.new(locator(selector))
    end

    def get_by_role(role, **options)
      step(Query.new(:role, role: role.to_s, options: ByRole.new(**options)))
    end

    def get_by_text(text, exact: false)
      step(Query.new(:text, text: TextMatch.check!(text), exact: exact, light: false, legacy: false))
    end

    def get_by_label(text, exact: false)
      step(Query.new(:label, text: TextMatch.check!(text), exact: exact))
    end

    def get_by_placeholder(text, exact: false)
      step(Query.new(:attr, method: "getByPlaceholder", attr: "placeholder", value: TextMatch.check!(text), exact: exact))
    end

    def get_by_alt_text(text, exact: false)
      step(Query.new(:attr, method: "getByAltText", attr: "alt", value: TextMatch.check!(text), exact: exact))
    end

    def get_by_title(text, exact: false)
      step(Query.new(:attr, method: "getByTitle", attr: "title", value: TextMatch.check!(text), exact: exact))
    end

    def get_by_test_id(id)
      step(Query.new(:attr, method: "getByTestId", attr: page.test_id_attribute, value: TextMatch.check!(id), exact: true))
    end

    # --- engine calls ---------------------------------------------------

    def steps
      chain.wire_checked
    rescue Query::InvalidSelector => e
      raise JavaScriptError, e.message
    end

    def request(op, args)
      { steps: steps, op: op, args: args, many: false, first: false }
    end

    def strict_error(api, r)
      list = (r["strict"] || []).each_with_index.map { |p, i| "    #{i + 1}) #{p}" }
      StrictModeError.new("#{api}: Error: strict mode violation: #{self} resolved to #{r['n'] || 0} elements:\n#{list.join("\n")}\n")
    end

    # --- actions --------------------------------------------------------

    # Click the element with trusted native input: vibesurfer waits for
    # it, clicks, lets focus settle, and clicks again if a re-render
    # swallowed the click. button: "left" | "right" | "middle",
    # click_count:, modifiers: ["Shift", "ControlOrMeta", ...],
    # position: { x:, y: }, force:, trial:, timeout: (ms).
    def click(button: "left", click_count: 1, modifiers: [], position: nil, force: false, trial: false, timeout: nil, delay: nil, no_wait_after: nil) # rubocop:disable Lint/UnusedMethodArgument
      pos = position && { "x" => (position[:x] || position["x"]).to_f, "y" => (position[:y] || position["y"]).to_f }
      point = { "position" => pos, "force" => force }
      budget = budget(timeout)
      if trial
        wait_one("locator.click", "clickPoint", point, timeout)
        return nil
      end
      c = { "mode" => page.input_mode }
      c["button"] = button.to_s if %w[right middle].include?(button.to_s)
      c["count"] = [click_count, 3].min if click_count > 1
      c["modifiers"] = modifiers.map { |m| Locator.modifier_wire(m) }.join(",") unless modifiers.empty?
      req = request("clickPoint", point)
      begin
        r = page.locate_waiting(req, budget, click: c)
        settled("locator.click", budget, r)
      rescue Error => e
        # A popup's own Close button: the click closed the page under it.
        return nil if page.closed_by_itself?(e)

        raise
      end
      nil
    end

    def dblclick(**opts)
      click(**opts, click_count: 2)
    end

    # Move the pointer over the element with trusted input.
    def hover(timeout: nil, force: false)
      pt = wait_one("locator.hover", "clickPoint", { "enabled" => false, "force" => force }, timeout)
      page.mouse_move(pt["x"].to_f, pt["y"].to_f)
    end

    # Replace the field's value (inputs, textareas, contenteditable).
    def fill(value, timeout: nil, force: nil) # rubocop:disable Lint/UnusedMethodArgument
      wait_one("locator.fill", "fill", { "value" => value.to_s }, timeout)
      nil
    end

    def clear(timeout: nil)
      fill("", timeout: timeout)
    end

    # Focus the element, then type with trusted per-character key
    # events, for editors that ignore `fill`.
    def press_sequentially(text, delay: nil, timeout: nil) # rubocop:disable Lint/UnusedMethodArgument
      wait_one("locator.pressSequentially", "focus", {}, timeout)
      page.type_trusted(text.to_s)
    end
    alias type press_sequentially

    # Focus the element and press a key or chord: `Enter`, `Control+A`.
    def press(key, timeout: nil)
      wait_one("locator.press", "press", { "key" => key }, timeout)
      nil
    end

    def focus(timeout: nil)
      wait_one("locator.focus", "focus", {}, timeout)
      nil
    end

    def blur(timeout: nil)
      wait_one("locator.blur", "blur", {}, timeout)
      nil
    end

    # Check or uncheck a checkbox or radio by clicking it.
    def set_checked(checked, timeout: nil, force: false)
      state = wait_one("locator.setChecked", "checked", {}, timeout)
      return nil if state == checked

      click(timeout: timeout, force: force)
      # The click's events may still be on their way to the page
      # (WebKitGTK sends each once the last is acknowledged), so give
      # the state a moment to change before calling the click a failure.
      deadline = Testsurfer.now + 1
      loop do
        found, v = peek("locator.setChecked", "checked", {})
        return nil if !found || v == checked
        raise JavaScriptError, "Clicking the checkbox did not change its state" if Testsurfer.now >= deadline

        sleep 0.01
      end
    end

    def check(**opts)
      set_checked(true, **opts)
    end

    def uncheck(**opts)
      set_checked(false, **opts)
    end

    # Select options: by value or label (a string or a list of them), or
    # with value:, label:, index: (each one or a list). Returns the
    # selected values. An empty list deselects all.
    def select_option(values = nil, value: nil, label: nil, index: nil, element: nil, timeout: nil, force: nil) # rubocop:disable Lint/UnusedMethodArgument
      wanted = []
      Array(values).each do |v|
        wanted << (v.is_a?(Hash) ? v.transform_keys(&:to_s) : { "valueOrLabel" => v.to_s })
      end
      Array(value).each { |v| wanted << { "value" => v.to_s } }
      Array(label).each { |v| wanted << { "label" => v.to_s } }
      Array(index).each { |v| wanted << { "index" => Integer(v) } }
      r = wait_one("locator.selectOption", "selectOption", { "values" => wanted }, timeout)
      (r.is_a?(Hash) ? r["values"] : nil) || []
    end

    # Set the files of an `<input type=file>`: paths, or hashes
    # { name:, mime_type:, buffer: }. An empty list clears them.
    def set_input_files(files, timeout: nil)
      payload = InputFiles.read(files, "locator.setInputFiles").map { |f| { "name" => f[:name], "mimeType" => f[:mime], "b64" => f[:b64] } }
      wait_one("locator.setInputFiles", "setFiles", { "files" => payload }, timeout)
      nil
    end

    # Select the element's text (inputs and contenteditable).
    def select_text(timeout: nil)
      wait_one("locator.selectText", "selectText", {}, timeout)
      nil
    end

    # Fire a DOM event on the element, e.g. `click` or `input`.
    def dispatch_event(type, event_init = nil, timeout: nil)
      wait_one("locator.dispatchEvent", "dispatch", { "type" => type, "init" => event_init || {} }, timeout)
      nil
    end

    def scroll_into_view_if_needed(timeout: nil)
      wait_one("locator.scrollIntoViewIfNeeded", "scroll", {}, timeout)
      nil
    end

    # Drag this element onto `target` with trusted pointer input.
    def drag_to(target, **)
      from = bounding_box || raise(TimeoutError, "locator.dragTo: #{self} is not rendered")
      to = target.bounding_box || raise(TimeoutError, "locator.dragTo: #{target} is not rendered")
      page.mouse_drag([from["x"] + from["width"] / 2.0, from["y"] + from["height"] / 2.0],
                      [to["x"] + to["width"] / 2.0, to["y"] + to["height"] / 2.0])
    end

    # Wait until the matches are "attached", "detached", "visible" (default) or "hidden".
    def wait_for(state: "visible", timeout: nil)
      b = budget(timeout)
      req = request("waitState", { "state" => state.to_s })
      req[:many] = true
      r = page.locate_waiting(req, b)
      raise strict_error("locator.waitFor", r) if r["k"] == "strict"
      return nil if r["k"] == "ok"

      raise TimeoutError, "locator.waitFor: Timeout #{b}ms exceeded.\nCall log:\n  - waiting for #{self} to be #{state}"
    end

    # --- reading --------------------------------------------------------

    def text_content(timeout: nil)
      wait_one("locator.textContent", "text", {}, timeout)
    end

    def inner_text(timeout: nil)
      wait_one("locator.innerText", "innerText", {}, timeout)
    end

    def inner_html(timeout: nil)
      wait_one("locator.innerHTML", "innerHTML", {}, timeout)
    end

    def get_attribute(name, timeout: nil)
      wait_one("locator.getAttribute", "attr", { "name" => name }, timeout)
    end

    def input_value(timeout: nil)
      wait_one("locator.inputValue", "value", {}, timeout)
    end

    def checked?(timeout: nil)
      wait_one("locator.isChecked", "checked", {}, timeout)
    end
    alias is_checked checked?

    def disabled?(timeout: nil)
      wait_one("locator.isDisabled", "disabled", {}, timeout)
    end
    alias is_disabled disabled?

    def enabled?(timeout: nil)
      !disabled?(timeout: timeout)
    end
    alias is_enabled enabled?

    def editable?(timeout: nil)
      wait_one("locator.isEditable", "editable", {}, timeout)
    end
    alias is_editable editable?

    def focused?(timeout: nil)
      wait_one("locator.isFocused", "focused", {}, timeout)
    end
    alias is_focused focused?

    # Whether the element is visible right now (no waiting).
    def visible?
      found, v = peek("locator.isVisible", "visible", {})
      found && v == true
    end
    alias is_visible visible?

    def hidden?
      !visible?
    end
    alias is_hidden hidden?

    # The number of current matches (no waiting).
    def count
      req = request("count", {})
      req[:many] = true
      r = page.locate(req)
      (r["n"] || 0).to_i
    rescue ContextDestroyedError
      # A navigation under the query: nothing matched in that document.
      0
    end

    # One locator per current match, in document order (no waiting).
    def all
      (0...count).map { |i| nth(i) }
    end

    def all_text_contents
      many("texts", {}) || []
    end

    def all_inner_texts
      many("innerTexts", {}) || []
    end

    # The element's box { "x", "y", "width", "height" }, or nil when it is not rendered.
    def bounding_box(timeout: nil)
      wait_one("locator.boundingBox", "box", {}, timeout)
    end

    # Call `function(element, arg)` in the page and return its result.
    def evaluate(function, arg: nil, timeout: nil)
      wait_one("locator.evaluate", "eval", { "arg" => Serialize.encode(arg) }, timeout, function)
    end

    # Call `function(elements, arg)` with every match and return its result.
    def evaluate_all(function, arg: nil)
      many("evalAll", { "arg" => Serialize.encode(arg) }, function)
    end

    # A handle to the element (Playwright's `elementHandle`), held in the page.
    def element_handle(timeout: nil)
      id = wait_one("locator.elementHandle", "adopt", {}, timeout)
      JSHandle.new(page, id, "element")
    end

    # Handles to every current match.
    def element_handles
      (many("adoptAll", {}) || []).map { |id| JSHandle.new(page, id, "element") }
    end

    def self.modifier_wire(m)
      case m.to_s
      when "ControlOrMeta" then RbConfig::CONFIG["host_os"].match?(/darwin/) ? "meta" : "ctrl"
      when "Control" then "ctrl"
      else m.to_s.downcase
      end
    end

    # Wait for one element and run `op` on it, as the daemon judges it ready.
    def wait_one(api, op, args, timeout, func = nil)
      b = budget(timeout)
      r = page.locate_waiting(request(op, args), b, func: func)
      settled(api, b, r)
    end

    # One-element op, no waiting: [found, value].
    def peek(api, op, args)
      r = page.locate(request(op, args))
      raise strict_error(api, r) if r["k"] == "strict"

      r["k"] == "none" ? [false, nil] : [true, r["v"]]
    end

    private

    def with(c)
      Locator.new(page, c)
    end

    def step(q)
      with(chain.then(Step.new(q)))
    end

    def budget(t)
      t || page.timeouts.action
    end

    # The value of a waited-on reply, or the error Playwright gives for it.
    def settled(api, budget, r)
      raise strict_error(api, r) if r["k"] == "strict"
      return r["v"] if r["k"] == "ok"

      why = r["why"] ? "\n  - #{r['why']}" : ""
      raise TimeoutError, "#{api}: Timeout #{budget}ms exceeded.\nCall log:\n  - waiting for #{self}#{why}"
    end

    # An op over all current matches.
    def many(op, args, func = nil)
      req = request(op, args)
      req[:many] = true
      page.locate(req, func: func)["v"]
    end
  end
end
