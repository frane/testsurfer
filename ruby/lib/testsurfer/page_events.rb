# frozen_string_literal: true

module Testsurfer
  # Events, waits, routes and bindings shared by pages and contexts.
  # The events come from the context's stream; a page in a context
  # opened without interception has none, and these calls say so.
  module EventTarget
    # Run the block for every `event` (`"console"`, `"request"`,
    # `"popup"`, ...) with its value. A `"dialog"` handler answers the
    # dialog (accept or dismiss it there); with none, dialogs are
    # dismissed, as in Playwright. Returns an id for `off`.
    def on(event, callable = nil, &blk)
      f = callable || blk
      raise UsageError, "on(#{event.inspect}) needs a block" if f.nil?

      if event.to_s == "dialog"
        events.sync { events.dialogs << [f, false] }
        return f
      end
      events.add_listener(event.to_s, false, f)
    end

    # `on`, for the next event only.
    def once(event, callable = nil, &blk)
      f = callable || blk
      raise UsageError, "once(#{event.inspect}) needs a block" if f.nil?

      if event.to_s == "dialog"
        events.sync { events.dialogs << [f, true] }
        return f
      end
      events.add_listener(event.to_s, true, f)
    end

    # Remove a listener: by the id `on` returned, or by event and block.
    def off(event_or_id, callable = nil)
      if event_or_id.to_s == "dialog"
        events.sync { events.dialogs.reject! { |f, _| callable.nil? || f == callable } }
      else
        events.remove_listener(event_or_id, callable)
      end
      nil
    end
    alias remove_listener off

    # The next `event` the predicate accepts. With a block, the block
    # runs after the wait is in place (the action that causes the event),
    # so the event cannot slip by. Returns the event's value.
    def expect_event(event, predicate: nil, timeout: nil, &action)
      name = event.to_s
      slot = events.waiter { |e| e.name == name && (predicate.nil? || predicate.call(e.value)) }
      action&.call
      Events.wait(slot, timeout || event_timeout, "#{wait_api_name}.waitForEvent").value
    end
    alias wait_for_event expect_event

    # Routes: answer every request whose URL matches (a `**` glob, an
    # exact URL, or a pattern) with the block, which gets the Route and
    # the Request. Later routes go first. `times:` limits the matches.
    def route(url, handler = nil, times: nil, &blk)
      need_events!("#{wait_api_name}.route")
      h = handler || blk
      raise UsageError, "route needs a handler" if h.nil?

      matcher = UrlMatcher.new(url) { |s| Testsurfer.resolve_against(base_url, s) }
      events.sync { events.routes << [matcher, h, times, EventState.next_id] }
      sync_routing
    end

    # Remove the routes for `url` (all of them without a handler, or the one with it).
    def unroute(url, handler = nil)
      events.sync do
        events.routes.reject! { |m, h, _, _| m.source == url && (handler.nil? || h == handler) }
      end
      sync_routing
    end

    # Remove every route.
    def unroute_all(**)
      events.sync { events.routes.clear }
      sync_routing
    end
  end

  class Page
    include EventTarget

    def wait_api_name
      "page"
    end

    def need_events!(what)
      return if context.events?

      raise UsageError, "#{what} needs an intercepting context (the default context options)"
    end

    def sync_routing
      context.hub.sync_routing(wire, session_id)
      nil
    end

    def event_timeout
      timeouts.action
    end

    # Make `name(...args)` in the page call the block here and resolve
    # with its result, as Playwright's `exposeFunction`. Survives navigations.
    def expose_function(name, callable = nil, &blk)
      need_events!("page.exposeFunction")
      f = callable || blk
      events.sync do
        raise UsageError, "Function \"#{name}\" has been already registered" if events.bindings.key?(name.to_s)

        events.bindings[name.to_s] = f
      end
      script = Events.binding_script(name.to_s)
      add_init_script(script)
      if page_id
        begin
          evaluate("(#{script}, 0)")
        rescue Error
          nil
        end
      end
      nil
    end

    # The next popup this page opens.
    def expect_popup(predicate: nil, timeout: nil, &blk)
      expect_event("popup", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_popup expect_popup

    def expect_download(predicate: nil, timeout: nil, &blk)
      expect_event("download", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_download expect_download

    def expect_console_message(predicate: nil, timeout: nil, &blk)
      expect_event("console", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_console_message expect_console_message

    def expect_file_chooser(predicate: nil, timeout: nil, &blk)
      expect_event("filechooser", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_file_chooser expect_file_chooser

    def expect_websocket(predicate: nil, timeout: nil, &blk)
      expect_event("websocket", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_web_socket expect_websocket
    alias wait_for_websocket expect_websocket

    def expect_worker(predicate: nil, timeout: nil, &blk)
      expect_event("worker", predicate: predicate, timeout: timeout, &blk)
    end
    alias wait_for_worker expect_worker

    # The next request whose URL matches (a glob, URL or pattern; or a block test).
    def expect_request(url_or_predicate, timeout: nil, &blk)
      test = url_test(url_or_predicate)
      expect_event("request", predicate: ->(r) { test.call(r) }, timeout: timeout, &blk)
    end
    alias wait_for_request expect_request

    # The next response whose URL matches.
    def expect_response(url_or_predicate, timeout: nil, &blk)
      test = url_test(url_or_predicate)
      expect_event("response", predicate: ->(r) { test.call(r) }, timeout: timeout, &blk)
    end
    alias wait_for_response expect_response

    # Returns once the page closes (the block runs first).
    def wait_for_close(timeout: nil, &blk)
      expect_event("close", timeout: timeout, &blk)
      nil
    end

    # Up to 200 recent console messages.
    def console_messages
      events.sync { events.console.dup }
    end

    # Up to 200 recent uncaught errors.
    def page_errors
      events.sync { events.errors.dup }
    end

    # Up to 100 recent requests.
    def requests
      events.sync { events.requests.dup }
    end

    # Answer the page's WebSockets whose URL matches with the block
    # (it gets a WebSocketRoute) instead of the server. Later routes go first.
    def route_web_socket(url, handler = nil, &blk)
      h = handler || blk
      matcher = UrlMatcher.new(url) { |s| resolve_url(s).sub("http", "ws") }
      hooks_sync { hook_state[:routes].unshift([matcher, h]) }
      on = "window.__ts && (window.__ts.wsRouting = true);"
      add_init_script(on)
      evaluate("() => { #{on} return null; }") if page_id
      nil
    end

    private

    def url_test(m)
      return m if m.respond_to?(:call)

      matcher = UrlMatcher.new(m) { |s| resolve_url(s) }
      ->(r) { matcher.match?(r.url) }
    end
  end
end
