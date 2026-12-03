# frozen_string_literal: true

module Testsurfer
  # How to open a context: Playwright's `browser.newContext` options, in snake_case.
  class ContextOptions
    KEYS = %i[isolated intercept ignore_https_errors user_agent locale timezone_id has_touch is_mobile
              java_script_enabled bypass_csp geolocation permissions offline extra_http_headers http_credentials
              color_scheme reduced_motion forced_colors contrast media storage_state record_video_dir
              record_video_size record_har_path record_har_url_filter record_har_content base_url viewport].freeze

    attr_reader(*KEYS)

    # isolated: its own in-memory cookie and storage jar, discarded on
    # close (default true). intercept: every request goes through
    # vibesurfer's proxy, which routes, network and page events need
    # (default true; isolated contexts only).
    def initialize(**opts)
      @isolated = true
      @intercept = true
      @java_script_enabled = true
      @permissions = []
      @extra_http_headers = {}
      opts.each do |k, v|
        raise UsageError, "new_context: unknown option #{k}" unless KEYS.include?(k)

        instance_variable_set("@#{k}", v)
      end
      @permissions = Array(@permissions).map(&:to_s)
    end

    def media_fields
      {
        "media" => media, "colorScheme" => color_scheme, "reducedMotion" => reduced_motion,
        "forcedColors" => forced_colors, "contrast" => contrast
      }.compact.transform_values(&:to_s)
    end

    # The `vs_emulate` options a new context starts with.
    def emulation
      m = {}
      m["userAgent"] = user_agent if user_agent
      m["locale"] = locale if locale
      m["timezoneId"] = timezone_id if timezone_id
      m["hasTouch"] = true if has_touch || is_mobile
      m["isMobile"] = true if is_mobile
      m["javaScriptEnabled"] = false unless java_script_enabled
      m["bypassCSP"] = true if bypass_csp
      m["geolocation"] = Emulation.geolocation(geolocation) if geolocation
      m["permissions"] = permissions unless permissions.empty?
      m["offline"] = true if offline
      m["extraHTTPHeaders"] = Emulation.headers(extra_http_headers) unless extra_http_headers.nil? || extra_http_headers.empty?
      m["httpCredentials"] = Emulation.credentials(http_credentials) if http_credentials
      m.merge(media_fields)
    end
  end

  # A set of pages sharing cookies and storage.
  class BrowserContext
    include EventTarget

    attr_reader :browser, :session_id, :hub, :record_video, :base_url, :viewport_override

    def self.open(browser, options)
      req = Wire::Request.new("vs_session_open")
      intercept = options.intercept && options.isolated
      req.flag("isolated") if options.isolated
      if intercept
        # Popups open as their own pages, and page events reach the same stream as the network's.
        req.flag("intercept").flag("popups").flag("events")
        req.flag("ignore-https-errors") if options.ignore_https_errors
      end
      resp = browser.wire.call(req)
      session_id = resp.body.first
      raise ConnectionError, "vs_session_open returned no session id" if session_id.nil?

      rv = options.record_video_dir && { dir: options.record_video_dir.to_s, width: options.record_video_size && (options.record_video_size[:width] || options.record_video_size["width"]) }
      ctx = new(browser, session_id, own: true, events: intercept, record_video: rv, options: options)
      ctx.granted.replace(options.permissions)
      Dispatch.start(ctx) if intercept
      ctx.emulate(options.emulation)
      ctx.apply_storage_state(StorageState.coerce(options.storage_state)) if options.storage_state
      if options.record_har_path
        ctx.start_har(options.record_har_path, options.record_har_url_filter, options.record_har_content)
        ctx.instance_variable_set(:@recording_har, true)
      end
      ctx
    end

    # The browser's own session as a context.
    def self.shared(browser)
      new(browser, browser.session_id, own: false, events: false, record_video: nil, options: ContextOptions.new)
    end

    def initialize(browser, session_id, own:, events:, record_video:, options:)
      @browser = browser
      @session_id = session_id
      @own = own
      @events_on = events
      @pages = []
      @hub = Hub.new
      @closed = false
      @init_scripts = []
      @granted = []
      @record_video = record_video
      @recording_har = false
      @base_url = options.base_url || browser.options.base_url
      @viewport_override = options.viewport && [Integer(options.viewport[:width] || options.viewport["width"]),
                                                Integer(options.viewport[:height] || options.viewport["height"])]
      @lock = Monitor.new
    end

    def wire
      browser.wire
    end

    def events
      hub.state
    end

    def events?
      @events_on
    end

    def closed?
      @lock.synchronize { @closed }
    end

    def granted
      @granted
    end

    def init_scripts
      @lock.synchronize { @init_scripts.dup }
    end

    def wait_api_name
      "browserContext"
    end

    def need_events!(what)
      return if events?

      raise UsageError, "#{what} needs an intercepting context (the default context options)"
    end

    def sync_routing
      hub.sync_routing(wire, session_id)
      nil
    end

    def event_timeout
      browser.options.timeouts.action
    end

    # Keep a page the context did not open itself (a popup).
    def remember(page)
      @lock.synchronize { @pages << page }
    end

    # A new page; `goto` loads a URL.
    def new_page
      page = Page.new(self)
      @lock.synchronize { @pages << page }
      page
    end

    # The pages open in this context, popups included.
    def pages
      @lock.synchronize do
        @pages.reject!(&:closed?)
        @pages.dup
      end
    end

    # A script every page of the context runs at the start of each document, before the page's own.
    def add_init_script(script = nil, path: nil)
      source = path ? File.read(path) : script.to_s
      @lock.synchronize { @init_scripts << source }
      pages.each { |p| p.install_init_script(source) }
      nil
    end

    # Make `name(...args)` in every page call the block here, as Playwright's `exposeFunction`.
    def expose_function(name, callable = nil, &blk)
      need_events!("context.exposeFunction")
      f = callable || blk
      events.sync do
        raise UsageError, "Function \"#{name}\" has been already registered" if events.bindings.key?(name.to_s)

        events.bindings[name.to_s] = f
      end
      script = Events.binding_script(name.to_s)
      add_init_script(script)
      pages.each do |p|
        p.evaluate("(#{script}, 0)")
      rescue Error
        nil
      end
      nil
    end

    # The next page opened in the context.
    def expect_page(predicate: nil, timeout: nil, &blk)
      expect_event("page", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_page expect_page

    # Close every page, and the context's session with its cookies and storage.
    def close(**)
      @lock.synchronize { @closed = true }
      ps = @lock.synchronize { @pages.slice!(0..) }
      ps.each(&:close)
      stop_har if @recording_har
      if @own
        begin
          wire.call(Wire::Request.new("vs_session_close").arg(session_id))
        rescue Error
          nil
        end
        browser.forget(self)
      end
      nil
    end

    # --- HAR ------------------------------------------------------------

    def start_har(path, url_filter, content)
      req = Wire::Request.new("vs_net_har").arg("record").arg(path.to_s)
      req.flag_value("url-filter", url_filter) if url_filter
      req.flag_value("content", content) if content
      har(req)
    end

    # Write the HAR the context is recording (closing it does too).
    def stop_har
      har(Wire::Request.new("vs_net_har").arg("stop"))
    end

    # Answer the context's requests from a HAR file, before any route.
    # not_found: "abort" (default) or "fallback".
    def route_from_har(path, url: nil, not_found: "abort", update: nil) # rubocop:disable Lint/UnusedMethodArgument
      req = Wire::Request.new("vs_net_har").arg("replay").arg(path.to_s)
      req.flag_value("url", url) if url
      req.flag_value("not-found", "fallback") if not_found.to_s == "fallback"
      har(req)
    end

    # --- tracing and clock ----------------------------------------------

    # Trace the context's actions, screenshots and network.
    def tracing
      Tracing.new(self)
    end

    # Fake time for every page of the context.
    def clock
      Clock.new(context: self)
    end

    # API requests that share this context's cookies.
    def request
      APIRequestContext.new(browser, jar: [:context, self], base_url: base_url)
    end

    # A page whose jar the cookie calls go through.
    def jar_page
      pages.each do |p|
        id = p.page_id
        return id if id
      end
      new_page.ensure_open
    end

    private

    def har(req)
      wire.call(req.flag_value("session", session_id))
      nil
    end
  end

  class Page
    # Answer requests from a HAR file, before any route. The daemon
    # replays per session, so the page's context answers from it too.
    def route_from_har(path, **opts)
      context.route_from_har(path, **opts)
    end

    # API requests that share the page's context cookies.
    def request
      context.request
    end

    # Fake time for this page.
    def clock
      Clock.new(page: self)
    end
  end
end
