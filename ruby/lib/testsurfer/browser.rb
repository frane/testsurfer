# frozen_string_literal: true

module Testsurfer
  # Default waits in milliseconds, as Playwright's test runner sets them.
  Timeouts = Struct.new(:action, :expect, :navigation) do
    def self.default
      new(10_000, 5_000, 30_000)
    end
  end

  # The options every page of a browser starts with.
  class LaunchOptions
    attr_accessor :timeouts, :input_mode, :base_url, :test_id_attribute, :viewport, :device_scale_factor

    # timeout: actions (ms), expect_timeout: assertions (ms),
    # navigation_timeout: navigations (ms). input_mode: "robotic"
    # (instant, for tests), "careful" or "human". viewport: { width:, height: }
    # or nil to keep the engine's own.
    def initialize(timeout: 10_000, expect_timeout: 5_000, navigation_timeout: 30_000, input_mode: "robotic",
                   base_url: nil, test_id_attribute: nil, viewport: { width: 1280, height: 720 }, device_scale_factor: 1)
      @timeouts = Timeouts.new(timeout, expect_timeout, navigation_timeout)
      @input_mode = input_mode.to_s
      @base_url = base_url
      @test_id_attribute = test_id_attribute
      @viewport = viewport && [Integer(viewport[:width] || viewport["width"]), Integer(viewport[:height] || viewport["height"])]
      @device_scale_factor = device_scale_factor
    end
  end

  # A connection to the vibesurfer daemon with a session of its own.
  class Browser
    attr_reader :wire, :session_id, :options, :version

    # Connect to the daemon (fetching and starting it if needed) and open
    # a session. With a block, yields the browser and closes it after.
    def self.launch(**options)
      browser = connect(Daemon.address, **options)
      return browser unless block_given?

      begin
        yield browser
      ensure
        browser.close
      end
    end

    # Connect to a daemon at `address` (its socket path, or pipe on Windows).
    def self.connect(address, **options)
      wire = Wire::Pool.new(address)
      status = wire.call(Wire::Request.new("vs_status"))
      version, flags = daemon_line(status.body)
      unless flags.include?("locate")
        raise ConnectionError,
              "vibesurfer #{version} is too old for testsurfer: it needs #{PINNED_VIBESURFER} or newer (the `locate` capability)"
      end

      open = wire.call(Wire::Request.new("vs_session_open"))
      session_id = open.body.first
      raise ConnectionError, "vs_session_open returned no session id" if session_id.nil?

      new(wire, session_id, LaunchOptions.new(**options), version)
    end

    # The version and capability flags from `vs_status`'s `daemon` line.
    def self.daemon_line(body)
      version = +""
      flags = []
      line = body.find { |l| l.start_with?("daemon") }
      line&.split("\t")&.drop(1)&.each do |field|
        k, v = field.split("=", 2)
        version = v if k == "version"
        flags = v.split(",").map(&:strip) if k == "flags"
      end
      [version, flags]
    end

    def initialize(wire, session_id, options, version)
      @wire = wire
      @session_id = session_id
      @options = options
      @version = version
      @contexts = []
      @default_context = nil
      @closed = false
      @lock = Mutex.new
    end

    # A new context: its own session, with its own cookie and storage
    # jar, discarded on close, as a Playwright context is. See
    # BrowserContext::Options for the keywords.
    def new_context(**options)
      ctx = BrowserContext.open(self, ContextOptions.new(**options))
      @lock.synchronize { @contexts << ctx }
      return ctx unless block_given?

      begin
        yield ctx
      ensure
        ctx.close
      end
    end

    # The context the browser's own session is.
    def default_context
      @lock.synchronize { @default_context ||= BrowserContext.shared(self) }
    end

    # A new page in a new context of its own, as Playwright's `browser.newPage`.
    def new_page(**context_options)
      new_context(**context_options).new_page
    end

    # Whether the browser is open (`close` not called yet).
    def connected?
      !@closed
    end
    alias is_connected connected?

    # The contexts this browser opened, the default one first.
    def contexts
      @lock.synchronize { [@default_context].compact + @contexts.dup }
    end

    # Close every context and the session.
    def close
      @closed = true
      ctxs = @lock.synchronize { @contexts.slice!(0..) }
      ctxs.each do |c|
        c.close
      rescue Error
        nil
      end
      dc = @lock.synchronize { d = @default_context; @default_context = nil; d }
      begin
        dc&.close
      rescue Error
        nil
      end
      begin
        @wire.call(Wire::Request.new("vs_session_close").arg(@session_id))
      rescue Error
        nil
      end
      nil
    end

    def forget(ctx)
      @lock.synchronize { @contexts.delete(ctx) }
    end

    # Launch with a context kept in `user_data_dir`: cookies and
    # localStorage load on launch and are written back on close.
    def self.launch_persistent_context(user_data_dir, launch: {}, **context_options)
      FileUtils.mkdir_p(user_data_dir)
      file = File.join(user_data_dir, "testsurfer-state.json")
      context_options[:storage_state] = StorageState.load(file) if File.exist?(file)
      browser = Browser.launch(**launch)
      ctx = browser.new_context(**context_options)
      PersistentContext.new(browser, ctx, file)
    end
  end

  # Connect and launch: `Testsurfer.launch(base_url: "http://localhost:3000") { |browser| ... }`.
  def self.launch(**options, &blk)
    Browser.launch(**options, &blk)
  end
end
