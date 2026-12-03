# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # A WebSocket message: text, or binary (`binary?`).
  class WsPayload
    attr_reader :data

    def initialize(data, binary: false)
      @data = data
      @binary = binary
    end

    def self.from_wire(d)
      return new("") unless d.is_a?(Hash)
      return new(Base64.decode64(d["b"]), binary: true) if d["b"].is_a?(String)

      new(d["s"].to_s)
    end

    def self.of(m)
      m.is_a?(WsPayload) ? m : new(m.to_s)
    end

    def binary?
      @binary
    end

    def wire
      @binary ? { "b" => Base64.strict_encode64(@data) } : { "s" => @data }
    end

    # The text of a text message (a binary one as UTF-8).
    def text
      @binary ? @data.dup.force_encoding(Encoding::UTF_8).scrub : @data
    end
    alias to_s text

    def ==(other)
      other = WsPayload.new(other) if other.is_a?(String)
      other.is_a?(WsPayload) && other.data == data && other.binary? == binary?
    end
  end

  # A WebSocket the page opened (Playwright's `page.on("websocket")`).
  # Its events are kept, so a wait never misses one that came first.
  class WebSocket
    attr_reader :url

    def initialize(url)
      @url = url
      @history = [] # [kind, payload]
      @closed = false
      @lock = Mutex.new
      @cond = ConditionVariable.new
    end

    def push(kind, payload = nil)
      @lock.synchronize do
        return if kind == :close && @closed

        @closed = true if kind == :close
        @history << [kind, payload]
        @cond.broadcast
      end
    end

    def closed?
      @lock.synchronize { @closed }
    end
    alias is_closed closed?

    # The first event (`[kind, payload]`, kind one of :framesent,
    # :framereceived, :close, :socketerror) the block accepts.
    def wait_for_event(timeout: 30_000, &test)
      deadline = Testsurfer.now + timeout / 1000.0
      @lock.synchronize do
        loop do
          hit = @history.find { |e| test.call(*e) }
          return hit if hit

          left = deadline - Testsurfer.now
          raise TimeoutError, "webSocket.waitForEvent: Timeout #{timeout}ms exceeded" if left <= 0

          @cond.wait(@lock, left)
        end
      end
    end

    # The first frame the page sent.
    def wait_for_frame_sent(timeout: 30_000)
      wait_for_event(timeout: timeout) { |k, _| k == :framesent }[1]
    end

    # The first frame the page received.
    def wait_for_frame_received(timeout: 30_000)
      wait_for_event(timeout: timeout) { |k, _| k == :framereceived }[1]
    end

    def inspect
      "#<Testsurfer::WebSocket #{url}>"
    end
  end

  # A socket the page opened that a `route_web_socket` handler answers.
  # The page side talks to the page; `connect_to_server` gives the side
  # that talks to the real server.
  class WebSocketRoute
    attr_reader :url

    def initialize(page, id, url, server_side)
      @page = page
      @id = id
      @url = url
      @server_side = server_side
      @on_message = nil
      @on_close = nil
      @server = nil
      @lock = Mutex.new
    end

    # Send to the page (page side) or to the server (server side).
    def send(message)
      m = WsPayload.of(message)
      @page.socket(@id)&.push(:framereceived, m) unless @server_side
      @page.ws_call(@server_side ? "wsServerSend" : "wsDeliver", [@id, m.wire])
    end

    # Close the page's socket (page side) or the server's (server side).
    def close(code: nil, reason: nil)
      @page.ws_call(@server_side ? "wsServerClose" : "wsCloseFake", [@id, code || 1000, reason || ""])
    end

    # Handle each message (a WsPayload) instead of passing it on.
    def on_message(&handler)
      @lock.synchronize { @on_message = handler }
    end

    # Handle the close (code, reason) instead of passing it on.
    def on_close(&handler)
      @lock.synchronize { @on_close = handler }
    end

    # Connect to the real server; messages flow through unless a handler takes them.
    def connect_to_server
      raise UsageError, "connectToServer must be called on the page side" if @server_side

      s = nil
      created = @lock.synchronize do
        next false if @server

        @server = WebSocketRoute.new(@page, @id, @url, true)
        true
      end
      s = @lock.synchronize { @server }
      Testsurfer.spawn { @page.ws_call("wsConnect", [@id]) } if created
      s
    end

    def server
      @lock.synchronize { @server }
    end

    def message_handler
      @lock.synchronize { @on_message }
    end

    def close_handler
      @lock.synchronize { @on_close }
    end

    def on_page_message(m)
      if (h = message_handler)
        h.call(m)
      elsif (s = server)
        s.send(m)
      end
    end

    def on_server_message(m)
      h = server&.message_handler
      h ? h.call(m) : send(m)
    end

    def page_closed(code, reason)
      if (h = close_handler)
        h.call(code, reason)
      elsif (s = server)
        s.close(code: code, reason: reason)
      end
      @page.ws_call("wsCloseFake", [@id, code || 1000, reason || ""])
    end

    def server_closed(code, reason)
      h = server&.close_handler
      h ? h.call(code, reason) : close(code: code, reason: reason)
    end
  end

  # A dedicated worker the page started.
  class Worker
    attr_reader :url, :id, :page

    def initialize(page, id, url)
      @page = page
      @id = id
      @url = url
    end

    # Run `function` (or an expression) in the worker and return its result.
    def evaluate(function, arg: nil)
      src = Worker.function?(function) ? function : "() => (#{function})"
      @page.evaluate("([id, fn, arg]) => window.__ts.workerEval(id, fn, arg)", arg: [@id, src, arg])
    end

    def ==(other)
      other.is_a?(Worker) && other.id == id && other.page.equal?(page)
    end

    # Whether `src` is a function (`function ...`, `(a) => ...`, `a => ...`,
    # any of them `async`), not an expression.
    def self.function?(src)
      s = src.lstrip
      s = s.delete_prefix("async").lstrip if s.start_with?("async")
      return true if s.start_with?("(", "function")

      m = s.match(/\A[\p{Alnum}_$]+/)
      !m.nil? && s[m[0].length..].lstrip.start_with?("=>")
    end

    def inspect
      "#<Testsurfer::Worker #{url}>"
    end
  end

  # A file input the page tried to open (Playwright's `filechooser`).
  class FileChooser
    attr_reader :page

    def initialize(page, id, multiple)
      @page = page
      @id = id
      @multiple = multiple
    end

    def multiple?
      @multiple
    end
    alias is_multiple multiple?

    # Put `files` in the input, as a user picking them would (see Locator#set_input_files).
    def set_files(files)
      list = InputFiles.read(files, "fileChooser.setFiles").map { |f| { "name" => f[:name], "type" => f[:given_mime] || "", "b64" => f[:b64] } }
      @page.evaluate(<<~JS, arg: [@id, list])
        ([id, files]) => {
          const input = window.__ts.fcEls[id];
          const dt = new DataTransfer();
          for (const f of files) {
            const bin = atob(f.b64), u = new Uint8Array(bin.length);
            for (let i = 0; i < bin.length; i++) u[i] = bin.charCodeAt(i);
            dt.items.add(new File([u], f.name, { type: f.type }));
          }
          input.files = dt.files;
          input.dispatchEvent(new Event('input', { bubbles: true, composed: true }));
          input.dispatchEvent(new Event('change', { bubbles: true }));
          return null;
        }
      JS
      nil
    end
  end

  # A page's sockets, socket routes and workers, and the shim rows that feed them.
  module Hooks
    module_function

    # A shim row for sockets, workers or file choosers. Returns false for other rows.
    def hook_event(page, e)
      t = e["t"].to_s
      id = e["id"].is_a?(Integer) ? e["id"] : 0
      return socket_event(page, t, id, e) if t.start_with?("ws")

      state = page.events
      case t
      when "worker"
        w = Worker.new(page, id, e["url"].to_s)
        page.hooks_sync { page.hook_state[:workers][id] = w }
        state.deliver(Event.new("worker", w))
      when "workerClose"
        page.hooks_sync { page.hook_state[:workers].delete(id) }
      when "filechooser"
        state.deliver(Event.new("filechooser", FileChooser.new(page, id, e["multiple"] == true)))
      else
        return false
      end
      true
    end

    def socket_event(page, t, id, e)
      d = -> { WsPayload.from_wire(e["d"]) }
      code = e["code"].is_a?(Integer) ? e["code"] : nil
      reason = e["reason"].is_a?(String) ? e["reason"] : nil
      case t
      when "ws"
        ws = WebSocket.new(e["url"].to_s)
        page.hooks_sync { page.hook_state[:sockets][id] = ws }
        page.events.deliver(Event.new("websocket", ws))
      when "wsSent" then page.socket(id)&.push(:framesent, d.call)
      when "wsRecv" then page.socket(id)&.push(:framereceived, d.call)
      when "wsClose", "wsError"
        if (ws = page.socket(id))
          ws.push(:socketerror) if t == "wsError"
          ws.push(:close)
        end
      when "wsRouted" then routed_socket(page, id, e["url"].to_s)
      when "wsPageSend"
        page.socket(id)&.push(:framesent, d.call)
        if (r = page.routed(id))
          m = d.call
          Testsurfer.spawn { r.on_page_message(m) }
        end
      when "wsPageClose"
        if (r = page.routed(id))
          Testsurfer.spawn { r.page_closed(code, reason) }
        end
        page.socket(id)&.push(:close)
      when "wsServerMsg"
        if (r = page.routed(id))
          m = d.call
          Testsurfer.spawn { r.on_server_message(m) }
        end
      when "wsServerClose"
        if (r = page.routed(id))
          Testsurfer.spawn { r.server_closed(code, reason) }
        end
      when "wsServerOpen", "wsServerError" then nil
      else return false
      end
      true
    end

    # A socket the page opened while routing is on: kept, delivered, then
    # handed to the first route matching `url`, or connected to the server.
    def routed_socket(page, id, url)
      route = WebSocketRoute.new(page, id, url, false)
      ws = WebSocket.new(url)
      handler = page.hooks_sync do
        h = page.hook_state
        h[:sockets][id] = ws
        h[:routed][id] = route
        found = h[:routes].find { |m, _| m.match?(url) }
        found && found[1]
      end
      page.events.deliver(Event.new("websocket", ws))
      Testsurfer.spawn do
        page.ws_call("wsOpen", [id])
        if handler
          handler.call(route)
        else
          route.connect_to_server
        end
      end
    end
  end
end
