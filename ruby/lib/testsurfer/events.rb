# frozen_string_literal: true

require "json"
require "base64"

module Testsurfer
  # A console message from the page.
  class ConsoleMessage
    attr_reader :type, :text, :args, :worker

    def initialize(type:, text:, args:, worker:)
      @type = type
      @text = text
      @args = args
      @worker = worker
    end

    alias kind type

    def inspect
      "#<Testsurfer::ConsoleMessage #{type} #{text.inspect}>"
    end
  end

  # An uncaught error in the page.
  PageError = Struct.new(:name, :message, :stack, keyword_init: true)

  # An `alert`, `confirm` or `prompt` the page opened. Answer it, or it is dismissed.
  class Dialog
    attr_reader :type, :message, :default_value, :page

    def initialize(id:, type:, message:, default_value:, wire:, session_id:, page:)
      @id = id
      @type = type
      @message = message
      @default_value = default_value
      @wire = wire
      @session_id = session_id
      @page = page
      @answered = false
      @lock = Mutex.new
    end

    alias kind type

    # Accept (OK); a prompt gets `prompt_text`, or its default.
    def accept(prompt_text = nil)
      answer(true, prompt_text)
    end

    # Dismiss (Cancel).
    def dismiss
      answer(false, nil)
    end

    def answered?
      @lock.synchronize { @answered }
    end

    def inspect
      "#<Testsurfer::Dialog #{type} #{message.inspect}>"
    end

    private

    def answer(accept, text)
      @lock.synchronize do
        raise UsageError, "Cannot accept dialog which is already handled!" if @answered

        @answered = true
      end
      req = Wire::Request.new("vs_net_dialog").arg(@id).arg(accept ? "accept" : "dismiss").flag_value("session", @session_id)
      req.flag_value("text", text) unless text.nil?
      @wire.call(req)
      nil
    end
  end

  # Something a page reported: its Playwright name and its value.
  Event = Struct.new(:name, :value)

  # One page's (or the context's) listeners, waiters, logs and handlers.
  class EventState
    CONSOLE_CAP = 200
    REQUEST_CAP = 100

    attr_reader :lock, :listeners, :waiters, :dialogs, :bindings, :routes, :console, :errors, :requests
    attr_accessor :extra_headers

    @seq = 0
    @seq_lock = Mutex.new

    def self.next_id
      @seq_lock.synchronize { @seq += 1 }
    end

    def initialize
      @lock = Monitor.new
      @listeners = [] # [id, name, proc, once]
      @waiters = []   # [test, slot]
      @dialogs = []   # [proc, once]
      @bindings = {}
      @routes = []    # [matcher, handler, times_left or nil, id]
      @console = []
      @errors = []
      @requests = []
      @extra_headers = {}
    end

    def sync(&blk)
      @lock.synchronize(&blk)
    end

    # Hand `e` to waiters (once) and listeners.
    def deliver(e)
      calls = sync do
        @waiters.reject! do |test, slot|
          next true if slot.set?

          ok = begin
            test.call(e)
          rescue StandardError
            false
          end
          slot.set(e) if ok
          ok
        end
        picked = @listeners.select { |_, name, _, _| name.nil? || name == e.name }
        @listeners.reject! { |l| l[3] && picked.include?(l) }
        picked.map { |l| l[2] }
      end
      calls.each do |f|
        f.call(e.value)
      rescue StandardError => ex
        warn "testsurfer: a #{e.name} listener raised #{ex.class}: #{ex.message}"
      end
    end

    def add_listener(name, once, f)
      id = EventState.next_id
      sync { @listeners << [id, name&.to_s, f, once] }
      id
    end

    def remove_listener(name_or_id, f = nil)
      sync do
        @listeners.reject! do |id, name, g, _|
          name_or_id.is_a?(Integer) ? id == name_or_id : (name == name_or_id.to_s && (f.nil? || g == f))
        end
      end
    end

    def waiter(&test)
      slot = Slot.new
      sync { @waiters << [test, slot] }
      slot
    end

    def push_capped(list, item, cap)
      sync do
        list << item
        list.shift if list.length > cap
      end
    end
  end

  # Waiting on an event slot, with Playwright's messages.
  module Events
    POLL_WAIT_MS = 1000

    module_function

    def wait(slot, timeout_ms, what)
      ok, e = slot.wait(timeout_ms.to_i.zero? ? nil : timeout_ms / 1000.0)
      raise TimeoutError, "#{what}: Timeout #{timeout_ms}ms exceeded while waiting for event" unless ok

      e
    end

    # The page script that defines binding `name` (calls go through the shims' queue).
    def binding_script(name)
      n = JSON.generate(name)
      "(function(){if(window.top!==window)return;var ts=window.__ts;if(!ts)return;" \
        "window[#{n}]=function(){var args=[].slice.call(arguments);return new Promise(function(res,rej){" \
        "var id='b'+(++ts.seq);ts.wait[id]=function(d){if(d.ok)res(d.v);else rej(new Error(d.e));};" \
        "var enc;try{enc=JSON.parse(JSON.stringify(args));}catch(e){enc=[];}" \
        "ts.ev.push({t:'call',id:id,name:#{n},args:enc});});};})();"
    end
  end

  # The context side: its pages by id, the requests in flight, routing.
  class Hub
    attr_reader :state, :last_nav, :lock

    def initialize
      @lock = Monitor.new
      @pages = {}
      @popups = []
      @pending_popup = nil
      @requests = {}
      @routing = false
      @state = EventState.new
      @redirects = {}
      @last_nav = {}
      @sw_seq = 1 << 62
    end

    def register(page_id, page)
      @lock.synchronize { @pages[page_id] = page }
    end

    def page(id)
      @lock.synchronize { @pages[id] }
    end

    # Pages that get session-wide network events: every non-popup page.
    def net_pages
      @lock.synchronize { @pages.reject { |k, _| @popups.include?(k) }.to_a }
    end

    def take_pending_popup
      @lock.synchronize { p = @pending_popup; @pending_popup = nil; p }
    end

    def note_popup(id)
      @lock.synchronize do
        @popups << id
        @pending_popup = id
      end
    end

    def track(id, request, owners)
      @lock.synchronize { @requests[id] = [request, owners] }
    end

    def request(id)
      @lock.synchronize { @requests[id] }
    end

    def untrack(id)
      @lock.synchronize { @requests.delete(id) }
    end

    def take_redirect(url)
      @lock.synchronize { @redirects.delete(url) }
    end

    def note_redirect(url, request)
      @lock.synchronize { @redirects[url] = request }
    end

    def set_last_nav(page_id, response)
      @lock.synchronize { @last_nav[page_id] = response }
    end

    def forget_last_nav(page_id)
      @lock.synchronize { @last_nav.delete(page_id) }
    end

    def get_last_nav(page_id)
      @lock.synchronize { @last_nav[page_id] }
    end

    def next_sw_id
      @lock.synchronize { @sw_seq += 1 }
    end

    def routing?
      @lock.synchronize { @routing }
    end

    def all_pages
      @lock.synchronize { @pages.values }
    end

    def any_routes?
      all_pages.any? { |p| p.events.sync { !p.events.routes.empty? } } || @state.sync { !@state.routes.empty? }
    end

    # The context's extra headers, then the pages'.
    def extra_headers(pages)
      out = @state.sync { @state.extra_headers.dup }
      pages.each { |p| out.merge!(p.events.sync { p.events.extra_headers.dup }) }
      out
    end

    def any_extra_headers?
      all_pages.any? { |p| p.events.sync { !p.events.extra_headers.empty? } } || @state.sync { !@state.extra_headers.empty? }
    end

    # Hold requests while any route or extra header exists.
    def sync_routing(wire, session_id)
      want = any_routes? || any_extra_headers?
      changed = @lock.synchronize do
        c = @routing != want
        @routing = want
        c
      end
      return unless changed

      wire.call(Wire::Request.new("vs_net_route").arg(want ? "on" : "off").flag_value("session", session_id))
      nil
    end

    def deliver_to(owners, e)
      owners.each { |id| page(id)&.events&.deliver(e) }
      @state.deliver(e)
    end
  end

  # The background reader of a context's stream, and what it does with each event.
  module Dispatch
    module_function

    # Start reading the context's stream.
    def start(ctx)
      Thread.new do
        Thread.current.report_on_exception = false
        until ctx.closed?
          req = Wire::Request.new("vs_net_poll").flag_value("session", ctx.session_id).flag_value("wait-ms", Events::POLL_WAIT_MS)
          begin
            resp = ctx.wire.call(req)
          rescue Error
            sleep 0.1
            next
          end
          Net.parse_stream(resp.body).each do |ev|
            dispatch(ctx, ev)
          rescue StandardError => e
            warn "testsurfer: stream event #{ev[:type]}: #{e.class}: #{e.message}" if ENV["TESTSURFER_DEBUG"]
          end
        end
      end
    end

    def dispatch(ctx, ev)
      hub = ctx.hub
      case ev[:type]
      when :ev
        p = hub.page(ev[:page])
        ev[:events].each { |e| page_event(p, e) } if p
      when :req
        # A popup's own navigation goes to the popup; the rest to every other page.
        popup = ev[:nav] && ev[:main_frame] ? hub.take_pending_popup : nil
        pp = popup && hub.page(popup)
        owners = pp ? [[popup, pp]] : hub.net_pages
        # Extra headers are part of the request, as handlers and listeners see it.
        extra = hub.extra_headers(owners.map(&:last))
        headers = ev[:headers].merge(extra)
        # A hop of a redirect already reported: linked, and let through without routes.
        from = hub.take_redirect(ev[:url])
        request = Request.new(id: ev[:id], url: ev[:url], method: ev[:method], headers: headers, post_data: ev[:body],
                              resource_type: ev[:kind], navigation: ev[:nav], main_frame: ev[:main_frame],
                              wire: ctx.wire, session_id: ctx.session_id)
        request.redirected_from = from
        on_request(ctx, request, from, owners, !extra.empty?)
      when :res then on_response(hub, ev)
      when :fin
        r = hub.untrack(ev[:id])
        hub.deliver_to(r[1], Event.new("requestfinished", r[0])) if r
      when :fail
        r = hub.untrack(ev[:id])
        if r
          r[0].failure ||= ev[:error]
          hub.deliver_to(r[1], Event.new("requestfailed", r[0]))
        end
      when :page then on_popup(ctx, ev[:opener], ev[:page], ev[:url])
      when :close
        if (p = hub.page(ev[:page]))
          p.mark_closed
          p.events.deliver(Event.new("close", p))
        end
      when :crash
        p = hub.page(ev[:page])
        p&.events&.deliver(Event.new("crash", p))
      when :dialog
        p = hub.page(ev[:page])
        if p
          d = Dialog.new(id: ev[:id], type: ev[:kind], message: ev[:message], default_value: ev[:default],
                         wire: ctx.wire, session_id: ctx.session_id, page: p)
          on_dialog(p, d)
        end
      when :download
        p = hub.page(ev[:page])
        if p
          d = Download.new(page: p, id: ev[:id], filename: ev[:filename], size: ev[:size], mime: ev[:mime], url: ev[:url],
                           error: ev[:error])
          p.events.deliver(Event.new("download", d))
        end
      when :sw then service_worker_response(ctx, ev[:info])
      end
    end

    # A new request: linked to the redirect it continues, kept, delivered
    # to its pages and the context, then routed when routing is on.
    def on_request(ctx, request, from, owners, extended)
      hub = ctx.hub
      from.redirected_to = request if from
      hub.track(request.id, request, owners.map(&:first))
      owners.each do |_, p|
        p.events.push_capped(p.events.requests, request, EventState::REQUEST_CAP)
        p.events.deliver(Event.new("request", request))
      end
      hub.state.deliver(Event.new("request", request))
      return unless hub.routing?

      pages = from ? [] : owners.map(&:last)
      Testsurfer.spawn { route(ctx, request, pages, !from.nil?, extended) }
    end

    # A response to a known request: attached to it, noted as a redirect
    # or a page's last navigation, and delivered.
    def on_response(hub, ev)
      r = hub.request(ev[:id])
      return unless r

      request, owners = r
      response = Response.new(id: ev[:id], url: ev[:url], status: ev[:status], status_text: ev[:reason], headers: ev[:headers],
                              request: request)
      request.response = response
      if (300..399).cover?(ev[:status])
        if (loc = response.header("location"))
          hub.note_redirect(Testsurfer.resolve_against(response.url, loc), request)
        end
      elsif request.navigation_request? && request.main_frame?
        owners.each { |o| hub.set_last_nav(o, response) }
      end
      hub.deliver_to(owners, Event.new("response", response))
    end

    # A page the daemon opened as a popup: adopted, linked to its opener,
    # and delivered to the opener and the context.
    def on_popup(ctx, opener, page_id, url)
      hub = ctx.hub
      popup = Page.adopt(ctx, page_id, url)
      hub.note_popup(page_id)
      ctx.remember(popup)
      if (o = hub.page(opener))
        popup.opener = o
        o.events.deliver(Event.new("popup", popup))
      end
      hub.state.deliver(Event.new("page", popup))
    end

    # A dialog on `p`: delivered, then answered by the page's first dialog
    # handler, or dismissed when it has none.
    def on_dialog(p, dialog)
      handler = p.events.sync do
        h = p.events.dialogs.first
        p.events.dialogs.shift if h && h[1]
        h && h[0]
      end
      p.events.deliver(Event.new("dialog", dialog))
      Testsurfer.spawn do
        if handler
          handler.call(dialog)
        else
          # No handler: dismissed, as Playwright does.
          dialog.dismiss
        end
      end
    end

    # A response a service worker built: a request and its response, body
    # included, for every non-popup page.
    def service_worker_response(ctx, info)
      hub = ctx.hub
      id = hub.next_sw_id
      pairs = ->(k) { (info[k] || []).to_h { |p| [p[0].to_s.downcase, p[1].to_s] } }
      request = Request.new(id: id, url: info["url"].to_s, method: info["method"].to_s, headers: pairs["headers"], post_data: nil,
                            resource_type: "fetch", navigation: false, main_frame: true, wire: ctx.wire, session_id: ctx.session_id)
      response = Response.new(id: id, url: info["url"].to_s, status: (info["status"] || 200).to_i, status_text: info["statusText"].to_s,
                              headers: pairs["responseHeaders"], request: request, from_service_worker: true,
                              body: Net.unb64(info["body"].to_s))
      request.response = response
      owners = hub.net_pages.map(&:first)
      hub.deliver_to(owners, Event.new("request", request))
      hub.deliver_to(owners, Event.new("response", response))
      hub.deliver_to(owners, Event.new("requestfinished", request))
    end

    # A page event the shims recorded.
    def page_event(page, e)
      return if Hooks.hook_event(page, e)

      state = page.events
      case e["t"].to_s
      when "console"
        args = (e["args"] || []).map { |x| x.is_a?(Hash) ? x["v"] : nil }
        w = e["worker"].is_a?(Integer) ? page.worker(e["worker"]) : nil
        m = ConsoleMessage.new(type: e["type"] || "log", text: e["text"].to_s, args: args, worker: w)
        state.push_capped(state.console, m, EventState::CONSOLE_CAP)
        state.deliver(Event.new("console", m))
      when "pageerror"
        err = PageError.new(name: e["name"] || "Error", message: e["message"].to_s, stack: e["stack"].to_s)
        state.push_capped(state.errors, err, EventState::CONSOLE_CAP)
        state.deliver(Event.new("pageerror", err))
      when "nav"
        url = e["url"].to_s
        page.note_location(url)
        state.deliver(Event.new("framenavigated", url))
      when "domcontentloaded" then state.deliver(Event.new("domcontentloaded", page))
      when "load" then state.deliver(Event.new("load", page))
      when "call"
        name = e["name"].to_s
        id = e["id"]
        args = e["args"].is_a?(Array) ? e["args"] : []
        binding = state.sync { state.bindings[name] } || page.context.hub.state.sync { page.context.hub.state.bindings[name] }
        Testsurfer.spawn do
          d = if binding
                begin
                  v = binding.call(*args)
                  v.nil? ? { "ok" => true } : { "ok" => true, "v" => v }
                rescue StandardError => ex
                  { "ok" => false, "e" => ex.message }
                end
              else
                { "ok" => true }
              end
          page.engine_call("window.__ts ? window.__ts.settle(#{JSON.generate(id)}, #{JSON.generate(d)}) : 'gone'", nil)
        end
      when "request", "response", "requestfailed"
        # In proxy mode the stream reports every request; the shims' copies would double them.
        nil
      else state.deliver(Event.new("other", e))
      end
    end

    # Run the routes for a held request: the owning pages' first, then
    # the context's; with none deciding, it continues. A redirect hop
    # skips them. Extra headers go on whichever way it continues.
    def route(ctx, request, pages, skip_routes, extended)
      fallthrough = { headers: extended ? request.headers.dup : nil }
      states = skip_routes ? [] : pages.map(&:events) + [ctx.hub.state]
      states.each do |state|
        # Later routes take precedence, as in Playwright.
        entries = state.sync do
          picked = []
          state.routes.reverse_each do |r|
            next unless r[0].match?(request.url) && r[2] != 0

            r[2] -= 1 if r[2]
            picked << r[1]
          end
          state.routes.reject! { |r| r[2] == 0 }
          picked
        end
        entries.each do |handler|
          route = Route.new(request, fallthrough.dup)
          failed = false
          begin
            # A handler takes the route, or the route and the request.
            a = handler.arity
            a == 2 || a == -1 || a <= -3 ? handler.call(route, request) : handler.call(route)
          rescue StandardError => e
            failed = true
            warn "testsurfer: a route handler raised #{e.class}: #{e.message}"
          end
          case route.settled
          when :fell_back then fallthrough = route.fallthrough
          when :decided then return
          else
            # Returned without deciding: the request waits, as in
            # Playwright, unless the handler failed.
            begin
              route.abort if failed
            rescue Error
              nil
            end
            return
          end
        end
      end
      begin
        Route.new(request, fallthrough).continue
      rescue Error
        nil
      end
    end
  end
end
