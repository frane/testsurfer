# frozen_string_literal: true

require "json"
require "fileutils"

module Testsurfer
  # A storage state, as Playwright saves it: a hash with "cookies" (see
  # Cookies) and "origins" ([{ "origin", "localStorage" => [{ "name", "value" }] }]).
  module StorageState
    module_function

    # Read a state saved with `storage_state(path: ...)`.
    def load(path)
      coerce(JSON.parse(File.read(path)))
    rescue SystemCallError, JSON::ParserError => e
      raise UsageError, "storageState #{path}: #{e.message}"
    end

    # A state from a hash (string or symbol keys) or a path to its JSON.
    def coerce(s)
      return load(s.to_s) if s.is_a?(String) || (defined?(Pathname) && s.is_a?(Pathname))

      h = JSON.parse(JSON.generate(s))
      { "cookies" => h["cookies"] || [], "origins" => h["origins"] || [] }
    end

    def save(state, path)
      FileUtils.mkdir_p(File.dirname(path))
      File.write(path, JSON.pretty_generate(state))
    rescue SystemCallError => e
      raise UsageError, "storageState #{path}: #{e.message}"
    end
  end

  class BrowserContext
    READ_ORIGIN = <<~JS
      () => {
        const o = location.origin;
        if (!o || o === 'null') return null;
        const items = [];
        for (let i = 0; i < localStorage.length; i++) {
          const k = localStorage.key(i);
          if (k !== null) items.push({ name: k, value: localStorage.getItem(k) ?? '' });
        }
        return { origin: o, localStorage: items };
      }
    JS

    # The context's cookies and the localStorage of its pages' origins;
    # with `path`, also written there as JSON.
    def storage_state(path: nil)
      origins = []
      pages.each do |p|
        next if p.page_id.nil?

        o = begin
          p.evaluate(READ_ORIGIN)
        rescue Error
          nil
        end
        next unless o.is_a?(Hash) && !o["localStorage"].to_a.empty?

        origins << o unless origins.any? { |x| x["origin"] == o["origin"] }
      end
      state = { "cookies" => cookies, "origins" => origins }
      StorageState.save(state, path) if path
      state
    end

    # Put a state's cookies in the jar and its localStorage in each origin.
    def apply_storage_state(state)
      add_cookies(state["cookies"]) unless state["cookies"].empty?
      origins = state["origins"].reject { |o| o["localStorage"].to_a.empty? }
      return if origins.empty?

      # A page at each origin, its document made up by a route, sets the items.
      page = new_page
      origins.each do |o|
        url = "#{o['origin']}/__testsurfer_storage_state__"
        page.route(url) { |r| r.fulfill(body: "<!doctype html><title>storage</title>", content_type: "text/html") }
        page.goto(url)
        page.evaluate("(items) => { for (const i of items) localStorage.setItem(i.name, i.value); }", arg: o["localStorage"])
        page.unroute_all
      end
      page.close
    end
  end

  # A context whose cookies and localStorage live in a directory: loaded
  # on launch, written back on `close`, so a later launch with the same
  # directory starts where this one ended. Session cookies end with it.
  class PersistentContext
    attr_reader :browser, :context

    def initialize(browser, context, file)
      @browser = browser
      @context = context
      @file = file
    end

    # Save the state to the directory, then close the context and the browser.
    def close
      begin
        state = @context.storage_state
        state["cookies"] = state["cookies"].select { |c| c["expires"].positive? }
        StorageState.save(state, @file)
      rescue Error
        nil
      end
      @context.close
      @browser.close
    end

    def method_missing(name, *args, **kw, &blk)
      return super unless @context.respond_to?(name)

      @context.public_send(name, *args, **kw, &blk)
    end

    def respond_to_missing?(name, include_private = false)
      @context.respond_to?(name) || super
    end
  end

  # A page's localStorage or sessionStorage, for its current origin.
  class WebStorage
    def initialize(page, area)
      @page = page
      @area = area
    end

    def get_item(name)
      call("return s.getItem(a);", name)
    end
    alias [] get_item

    def set_item(name, value)
      call("s.setItem(a[0], a[1]); return null;", [name.to_s, value.to_s])
      nil
    end
    alias []= set_item

    def remove_item(name)
      call("s.removeItem(a); return null;", name)
      nil
    end

    def clear
      call("s.clear(); return null;", nil)
      nil
    end

    # Every item, in key order: [{ "name", "value" }].
    def items
      call("const out = []; for (let i = 0; i < s.length; i++) { const k = s.key(i); out.push({ name: k, value: s.getItem(k) ?? '' }); } return out;", nil)
    end

    private

    def call(body, arg)
      @page.evaluate("(a) => { const s = window.#{@area}; #{body} }", arg: arg)
    end
  end

  class Page
    # The page's localStorage, for its current origin.
    def local_storage
      WebStorage.new(self, "localStorage")
    end

    # The page's sessionStorage, for its current origin.
    def session_storage
      WebStorage.new(self, "sessionStorage")
    end
  end
end
