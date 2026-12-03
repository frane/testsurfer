# frozen_string_literal: true

require "json"
require "monitor"

module Testsurfer
  # One page (a web view) in a context.
  class Page
    # How long `goto` waits for the stream reader to hand over the document's response.
    NAV_RESPONSE_GRACE = 1.0
    # The longest single `vs_locate` wait; longer ones are several, so each
    # stays inside the wire's request timeout.
    LOCATE_CHUNK_MS = 30_000

    attr_reader :context, :wire, :session_id, :events, :input_mode, :base_url, :hook_state
    attr_accessor :opener

    def initialize(context, page_id: nil, url: "about:blank")
      browser = context.browser
      o = browser.options
      @context = context
      @wire = browser.wire
      @session_id = context.session_id
      @timeouts = o.timeouts.dup
      @input_mode = o.input_mode
      @base_url = context.base_url
      @test_id_attribute = o.test_id_attribute || "data-testid"
      @viewport = context.viewport_override || o.viewport
      @dpr = o.device_scale_factor
      @page_id = page_id
      @open_lock = Monitor.new
      @state_lock = Mutex.new
      @token = +""
      @last_href = url
      @closed = false
      @pointer = { at: [0.0, 0.0], pressed_at: nil }
      @events = EventState.new
      @opener = nil
      @init_scripts = []
      @hook_state = { sockets: {}, routed: {}, routes: [], workers: {} }
      @hooks_lock = Monitor.new
      @recorder = nil
    end

    # A page the daemon opened on its own (a popup), already at `url`.
    def self.adopt(context, page_id, url)
      page = new(context, page_id: page_id, url: url)
      context.hub.register(page_id, page)
      page
    end

    def inspect
      "#<Testsurfer::Page #{url}>"
    end

    # --- internals shared with the other files --------------------------

    def timeouts
      @state_lock.synchronize { @timeouts.dup }
    end

    def test_id_attribute
      @state_lock.synchronize { @test_id_attribute }
    end

    def note_location(href)
      @state_lock.synchronize { @last_href = href.to_s }
    end

    def token
      @state_lock.synchronize { @token.dup }
    end

    def set_token(t)
      @state_lock.synchronize { @token = t.to_s }
    end

    def pointer
      @state_lock.synchronize { @pointer.dup }
    end

    def update_pointer
      @state_lock.synchronize { yield @pointer }
    end

    def hooks_sync(&blk)
      @hooks_lock.synchronize(&blk)
    end

    def socket(id)
      hooks_sync { @hook_state[:sockets][id] }
    end

    def routed(id)
      hooks_sync { @hook_state[:routed][id] }
    end

    def worker(id)
      hooks_sync { @hook_state[:workers][id] }
    end

    # The page's running workers.
    def workers
      hooks_sync { @hook_state[:workers].values }
    end

    def ws_call(f, args)
      evaluate("(a) => { if (window.__ts && window.__ts.#{f}) window.__ts.#{f}(...a); return null; }", arg: args)
      nil
    end

    # The page id once the web view is open, else nil.
    def page_id
      @open_lock.synchronize { @page_id }
    end

    # The page id, opening a blank web view if the page has none yet.
    def ensure_open
      @open_lock.synchronize do
        return @page_id if @page_id
        raise UsageError, "Target page, context or browser has been closed" if closed?

        @page_id = open_view("about:blank")
      end
    end

    # The context's init scripts, then this page's.
    def all_init_scripts
      @context.init_scripts + @state_lock.synchronize { @init_scripts.dup }
    end

    # Open a web view at `url`, sized to the page's viewport. Init
    # scripts must be in place before the first document, so a page
    # with any opens blank, installs them, then loads.
    def open_view(url)
      scripts = all_init_scripts
      first = scripts.empty? ? url : "about:blank"
      resp = @wire.call(Wire::Request.new("vs_open").arg(first).flag_value("session", @session_id))
      id = resp.body.first
      raise ProtocolError, "vs_open returned no page id for #{url}" if id.nil?

      set_token(resp.token)
      @context.hub.register(id, self)
      apply_viewport(id)
      begin_video(id, @context.record_video) if @context.record_video
      scripts.each do |s|
        @wire.call(Wire::Request.new("vs_init_script").arg(id).arg(s).flag_value("session", @session_id))
      end
      if first != url
        nav = @wire.call(Wire::Request.new("vs_goto").arg(id).arg(url).flag_value("session", @session_id))
        set_token(nav.token)
      end
      note_location(url)
      id
    end

    def apply_viewport(id)
      size = @state_lock.synchronize { @viewport }
      return unless size

      req = Wire::Request.new("vs_viewport").arg(id).arg("#{size[0]}x#{size[1]}")
                         .flag_value("session", @session_id).flag_value("dpr", Testsurfer.fmt_num(@dpr.to_f))
      @wire.call(req)
    end

    # Run `body` (an expression that may use the engine as `E`) in the
    # page, or the subframe with URL `frame`; its value, decoded.
    def engine_call(body, frame = nil)
      id = ensure_open
      req = Wire::Request.new("vs_engine").arg(id).arg(body).flag_value("session", @session_id)
      req.flag_value("frame", frame) if frame
      resp = @wire.call(req)
      line = resp.result_line
      raise ProtocolError, "vs_engine sent no result" if line.nil?

      r = Page.parse_json(line)
      raise Page.gone if r.nil? || (r.is_a?(Hash) && r["gone"] == true)

      note_location(r["u"]) if frame.nil? && r["u"].is_a?(String)
      raise Page.page_error(r["e"]) if r.key?("e")

      Serialize.decode(r["v"])
    end

    # One locator request: { steps:, op:, args:, many:, first: }. With
    # `wait`, the daemon retries until the element is ready. Returns the
    # reply hash ("k", "v", "n", "why", "strict", "sample", ...).
    def locate(req, wait: false, timeout: 0, func: nil, handlers: [], click: nil)
      id = ensure_open
      deadline = timeout.to_i.zero? ? nil : Testsurfer.now + timeout / 1000.0
      loop do
        chunk = if deadline
                  ((deadline - Testsurfer.now) * 1000).round.clamp(1, LOCATE_CHUNK_MS)
                else
                  LOCATE_CHUNK_MS
                end
        body = { "steps" => req[:steps], "op" => req[:op], "args" => req[:args], "wait" => wait }
        body["many"] = true if req[:many]
        body["first"] = true if req[:first]
        body["fn"] = func if func
        body["handlers"] = handlers unless handlers.empty?
        body["click"] = click if click
        call = Wire::Request.new("vs_locate").arg(id).arg(JSON.generate(body))
                            .flag_value("session", @session_id).flag_value("timeout", wait ? chunk : 0)
        resp = @wire.call(call)
        line = resp.result_line
        raise ProtocolError, "vs_locate sent no result" if line.nil?

        r = Page.parse_json(line)
        raise ProtocolError, "vs_locate sent #{line}" unless r.is_a?(Hash)
        raise Page.gone if r["gone"]

        note_location(r["u"]) if r["u"].is_a?(String)
        raise Page.page_error(r["e"]) if r["e"]

        r["v"] = Serialize.decode(r["v"])
        r["sample"] = Serialize.decode(r["sample"])
        unless r["clicks"].nil?
          r["token"] = resp.token
          r["change"] = resp.after_result
        end
        # A chunk of a longer wait ran out: wait on.
        next if r["timeout"] && (deadline.nil? || Testsurfer.now < deadline)

        return r
      end
    end

    # A locator request the daemon waits on until the element is ready,
    # more than one matches, or `timeout` (ms) runs out.
    def locate_waiting(req, timeout, func: nil, click: nil)
      r = locate(req, wait: true, timeout: timeout, func: func, click: click)
      set_token(r["token"]) if !r["clicks"].nil? && !r["token"].to_s.empty?
      r
    end

    def self.parse_json(line)
      JSON.parse(line)
    rescue JSON::ParserError => e
      raise ProtocolError, "vibesurfer sent a reply testsurfer cannot read: #{e.message}"
    end

    def self.gone
      ContextDestroyedError.new("Execution context was destroyed, most likely because of a navigation")
    end

    # A page error as Playwright prints one: `TypeError: Load failed`.
    def self.page_error(e)
      e = {} unless e.is_a?(Hash)
      n = e["name"]
      msg = n && n != "Error" && !n.empty? ? "#{n}: #{e['message']}" : e["message"].to_s
      JavaScriptError.new(msg)
    end

    # The page closed itself (`window.close()`).
    def mark_closed
      @state_lock.synchronize { @closed = true }
    end

    # Whether `e` came from a popup closing itself under the call: the
    # daemon no longer knows the page, and its close event arrives within a second.
    def closed_by_itself?(e)
      return false unless Testsurfer.daemon_code(e) == "NOT_FOUND" && e.message.include?("page=") && opener

      deadline = Testsurfer.now + 1
      sleep 0.02 while !closed? && Testsurfer.now < deadline
      closed?
    end

    # --- public API ----------------------------------------------------

    # Install `source` as a document-start script, if the page has a web view.
    def install_init_script(source)
      id = page_id
      @wire.call(Wire::Request.new("vs_init_script").arg(id).arg(source).flag_value("session", @session_id)) if id
      nil
    end

    # A script the page runs at the start of each later document, before its own scripts.
    def add_init_script(script = nil, path: nil)
      source = path ? File.read(path) : script.to_s
      @state_lock.synchronize { @init_scripts << source }
      install_init_script(source)
    end

    # Whether two objects are the same page.
    def same?(other)
      equal?(other)
    end

    # `url` against the base URL, when there is one and it is relative.
    def resolve_url(url)
      Testsurfer.resolve_against(@base_url, url)
    end

    # Navigate to `url` (relative to the base URL when one is set) and
    # wait for it to load. Returns the main document's Response, after
    # redirects, in a context with events; nil otherwise.
    def goto(url, timeout: nil, wait_until: nil) # rubocop:disable Lint/UnusedMethodArgument
      url = resolve_url(url.to_s)
      events_on = @context.events?
      hub = @context.hub
      # Only the fragment changes: a same-document navigation, which has
      # no load for the daemon to wait on (and no response, as in Playwright).
      if page_id && url.include?("#")
        here = evaluate("location.href")
        if here.is_a?(String) && here.split("#", 2)[0] == url.split("#", 2)[0]
          evaluate("(u) => { location.href = u; return null; }", arg: url)
          note_location(url)
          return nil
        end
      end
      id = @open_lock.synchronize do
        raise UsageError, "page.goto: Target page, context or browser has been closed" if closed?

        # With events, the page joins the hub before its document's request, so open blank first.
        if @page_id.nil? && events_on
          @page_id = open_view("about:blank")
          # Routes and extra headers set before the page existed hold requests now.
          hub.sync_routing(@wire, @session_id)
        end
        if @page_id
          hub.forget_last_nav(@page_id)
          req = Wire::Request.new("vs_goto").arg(@page_id).arg(url).flag_value("session", @session_id)
          resp = navigation_call(url) { @wire.call(req) }
          set_token(resp.token)
          note_location(url)
          @page_id
        else
          @page_id = navigation_call(url) { open_view(url) }
        end
      end
      # The engine reports the URL as loaded, which a redirect changes.
      begin
        href = engine_call("location.href")
        note_location(href) if href.is_a?(String)
      rescue Error
        nil
      end
      return nil if !events_on || url.start_with?("about:", "data:")

      # The response line is on the stream before the load ends; the
      # reader may not have handed it over yet.
      deadline = Testsurfer.now + NAV_RESPONSE_GRACE
      loop do
        r = hub.get_last_nav(id)
        return r if r
        return nil if Testsurfer.now >= deadline

        sleep 0.005
      end
    end

    # Headers every later request of the page carries.
    def set_extra_http_headers(headers)
      @events.extra_headers = headers.to_h { |k, v| [k.to_s.downcase, v.to_s] }
      @context.hub.sync_routing(@wire, @session_id)
    end

    # The page's URL as of the last call into it (actions, reads and
    # navigations all refresh it), as Playwright's `page.url`.
    def url
      href = @state_lock.synchronize { @last_href.dup }
      # WebKit percent-encodes data: URLs; show them as written.
      return Testsurfer.percent_decode(href) if href.start_with?("data:")

      href
    end

    def title
      evaluate("document.title")
    end

    # The document's HTML, doctype included.
    def content
      evaluate("(() => { const d = document.doctype; return (d ? '<!DOCTYPE ' + d.name + '>' : '') + document.documentElement.outerHTML; })()")
    end

    # Replace the document with `html`; its scripts run. On an http(s)
    # page the document is rewritten in place, keeping its origin;
    # otherwise the page loads the HTML as a data: URL.
    def set_content(html, timeout: nil) # rubocop:disable Lint/UnusedMethodArgument
      here = page_id ? url : ""
      if here.start_with?("http:", "https:")
        evaluate("(document.open(), document.write(#{Serialize.js_string(html)}), document.close(), 'ok')")
        wait_for_function("document.readyState === 'complete'", timeout: timeouts.navigation)
        return nil
      end
      goto("data:text/html;charset=utf-8,#{Testsurfer.percent_encode(html)}")
      nil
    end

    # Run `expression` in the page: an expression, or a function source
    # called with `arg`. Promises are awaited.
    def evaluate(expression, arg: nil)
      body = "(function(){var v=(#{expression});return typeof v==='function'?v(E.des(#{JSON.generate(Serialize.encode(arg))})):v;})()"
      engine_call(body)
    end

    # Poll `expression` until it is truthy; returns its value.
    def wait_for_function(expression, arg: nil, timeout: nil, polling: 16)
      timeout ||= timeouts.action
      deadline = Testsurfer.now + timeout / 1000.0
      loop do
        v = evaluate(expression, arg: arg)
        return v if Testsurfer.truthy?(v)
        raise TimeoutError, "page.waitForFunction: Timeout #{timeout}ms exceeded." if Testsurfer.now >= deadline

        sleep(polling.is_a?(Numeric) ? polling / 1000.0 : 0.016)
      end
    end

    # Wait for `ms` milliseconds. Prefer a web-first assertion: it waits only as long as it must.
    def wait_for_timeout(ms)
      sleep(ms / 1000.0)
      nil
    end

    # Resize the page: `set_viewport_size(width: 400, height: 300)`.
    def set_viewport_size(size = nil, width: nil, height: nil)
      if size
        width = size[:width] || size["width"]
        height = size[:height] || size["height"]
      end
      @state_lock.synchronize { @viewport = [Integer(width), Integer(height)] }
      id = page_id
      apply_viewport(id) if id
      nil
    end

    # The page size in CSS pixels: { width:, height: }, or nil.
    def viewport_size
      v = @state_lock.synchronize { @viewport }
      v && { width: v[0], height: v[1] }
    end

    # Change the default action timeout (ms) for this page.
    def set_default_timeout(ms)
      @state_lock.synchronize { @timeouts.action = ms }
    end

    def set_default_navigation_timeout(ms)
      @state_lock.synchronize { @timeouts.navigation = ms }
    end

    # The default assertion timeout (ms) for this page.
    def set_default_expect_timeout(ms)
      @state_lock.synchronize { @timeouts.expect = ms }
    end

    # A PNG of the viewport (or the whole page with `full_page`, or the
    # `clip` rectangle { x:, y:, width:, height: } in CSS px), at the
    # page's device scale factor. With `path`, also written there.
    def screenshot(path: nil, full_page: false, clip: nil)
      id = ensure_open
      req = Wire::Request.new("vs_capture").arg(id).flag_value("session", @session_id)
                         # At the page's own devicePixelRatio, which the screen may fix.
                         .flag_value("scale", "device")
      req.flag("full-page") if full_page
      if clip
        c = clip.to_h.transform_keys(&:to_s)
        req.flag_value("clip", %w[x y width height].map { |k| Testsurfer.fmt_num(c[k].to_f) }.join(","))
      end
      bytes = Page.read_capture(@wire.call(req).body)
      if path
        FileUtils.mkdir_p(File.dirname(path))
        File.binwrite(path, bytes)
      end
      bytes
    end

    # The PNG a `vs_capture` wrote: its body's first line is the file.
    def self.read_capture(body)
      file = body.first.to_s.strip
      raise ProtocolError, "vs_capture returned no path" if file.empty?

      File.binread(file)
    rescue SystemCallError => e
      raise ConnectionError, "vibesurfer daemon: #{e.message}"
    end

    # Close the page's web view.
    def close
      @state_lock.synchronize { @closed = true }
      id = @open_lock.synchronize { i = @page_id; @page_id = nil; i }
      if id
        finish_video(id)
        begin
          @wire.call(Wire::Request.new("vs_close").arg(id).flag_value("session", @session_id))
        rescue Error
          nil
        end
      end
      nil
    end

    def closed?
      @state_lock.synchronize { @closed }
    end
    alias is_closed closed?

    # --- locators -------------------------------------------------------

    def root(query)
      Locator.new(self, Chain.of(query))
    end

    # Elements matching a Playwright selector (CSS, `text=`, `role=`,
    # `>>` chains, ...), optionally filtered (has_text:, has_not_text:, has:, has_not:).
    def locator(selector, **filter)
      l = Locator.new(self, Selector.steps(selector))
      filter.empty? ? l : l.filter(**filter)
    end

    # Elements by ARIA role and options, as `getByRole`:
    # `get_by_role("button", name: "Go", exact: true)`.
    def get_by_role(role, **options)
      root(Query.new(:role, role: role.to_s, options: ByRole.new(**options)))
    end

    # Elements containing `text` (case-insensitive substring; with
    # `exact: true` the whole text, case-sensitively; a pattern as given).
    def get_by_text(text, exact: false)
      root(Query.new(:text, text: TextMatch.check!(text), exact: exact, light: false, legacy: false))
    end

    # Form controls by their label (or aria-label, aria-labelledby).
    def get_by_label(text, exact: false)
      root(Query.new(:label, text: TextMatch.check!(text), exact: exact))
    end

    def get_by_placeholder(text, exact: false)
      root(Query.new(:attr, method: "getByPlaceholder", attr: "placeholder", value: TextMatch.check!(text), exact: exact))
    end

    def get_by_alt_text(text, exact: false)
      root(Query.new(:attr, method: "getByAltText", attr: "alt", value: TextMatch.check!(text), exact: exact))
    end

    def get_by_title(text, exact: false)
      root(Query.new(:attr, method: "getByTitle", attr: "title", value: TextMatch.check!(text), exact: exact))
    end

    # Elements by test id (`data-testid`, or the launch option's attribute).
    def get_by_test_id(id)
      root(Query.new(:attr, method: "getByTestId", attr: test_id_attribute, value: TextMatch.check!(id), exact: true))
    end

    # Call `function(element, arg)` on the first element matching
    # `selector`, without waiting and without strict mode (Playwright's
    # `page.$eval`); an error when nothing matches.
    def eval_on_selector(selector, function, arg: nil)
      req = locator(selector).request("eval", { "arg" => Serialize.encode(arg) })
      req[:first] = true
      r = locate(req, func: function)
      raise UsageError, "page.$eval: Failed to find element matching selector \"#{selector}\"" if r["k"] == "none"

      r["v"]
    end

    # Call `function(elements, arg)` with every element matching `selector` (Playwright's `page.$$eval`).
    def eval_on_selector_all(selector, function, arg: nil)
      locator(selector).evaluate_all(function, arg: arg)
    end

    # PDF generation needs Chromium, as in Playwright on WebKit.
    def pdf(**)
      raise UsageError, "page.pdf: PDF generation is only supported for Headless Chromium"
    end

    private

    # A navigation failure as Playwright reports one.
    def navigation_call(url)
      yield
    rescue DaemonError => e
      raise TimeoutError, "page.goto: Timeout exceeded navigating to \"#{url}\"" if e.code == "TIMEOUT"

      raise e.exception("page.goto: #{e.message} navigating to \"#{url}\"")
    rescue Error => e
      raise e.exception("page.goto: #{e.message} navigating to \"#{url}\"")
    end
  end

  module_function

  def truthy?(v)
    case v
    when nil, false then false
    when Numeric then !v.zero? && !(v.is_a?(Float) && v.nan?)
    when String then !v.empty?
    else true
    end
  end

  # A number as Rust's `{}` prints an f64: no `.0` on whole numbers.
  def fmt_num(v)
    f = v.to_f
    f == f.round && f.abs < 1e15 ? f.round.to_s : f.to_s
  end

  # `v` rounded to two decimals, printed as `fmt_num` does.
  def fmt_coord(v)
    fmt_num((v.to_f * 100).round / 100.0)
  end

  # `url` against `base`, when there is one and `url` is relative.
  def resolve_against(base, url)
    return url if base.nil? || url.include?("://") || url.start_with?("data:", "about:")

    join_url(base, url)
  end

  # `path` against `base`, as a browser resolves a link.
  def join_url(base, path)
    start = base.index("://")
    return path if start.nil?

    start += 3
    slash = base.index("/", start)
    scheme_host, base_path = slash ? [base[0...slash], base[slash..]] : [base, "/"]
    return "#{scheme_host}#{path}" if path.start_with?("/")

    if path.start_with?("?", "#")
      cut = base_path.index(path[0]) || base_path.length
      return "#{scheme_host}#{base_path[0...cut]}#{path}"
    end
    dir = base_path[0..(base_path.rindex("/") || 0)]
    "#{scheme_host}#{dir}#{path}"
  end

  def percent_encode(s)
    s.to_s.b.each_byte.map do |b|
      c = b.chr
      c.match?(/[A-Za-z0-9\-_.!~*'()]/) ? c : format("%%%02X", b)
    end.join
  end

  def percent_decode(s)
    bytes = s.b
    out = +"".b
    i = 0
    while i < bytes.length
      if bytes[i] == "%" && i + 2 < bytes.length && bytes[i + 1, 2].match?(/\A\h\h\z/)
        out << bytes[i + 1, 2].to_i(16).chr
        i += 3
        next
      end
      out << bytes[i]
      i += 1
    end
    r = out.force_encoding(Encoding::UTF_8)
    r.valid_encoding? ? r : s
  end
end
