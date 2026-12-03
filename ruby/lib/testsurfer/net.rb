# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # Network: the requests and responses a context's pages make, and
  # routes that answer them. Every request passes vibesurfer's proxy (an
  # intercepting session); while a route is set, the proxy holds each
  # request until a handler (or, with none matching, testsurfer) decides.
  module Net
    module_function

    def b64(bytes)
      Base64.strict_encode64(bytes.to_s.b)
    end

    def unb64(s)
      Base64.decode64(s.to_s.strip)
    end

    def header_lines(h)
      h.map { |k, v| "#{k}: #{v}" }.join("\n")
    end

    def add_header(headers, line)
      k, v = line.split(": ", 2)
      v ||= ""
      k = k.downcase
      headers[k] = headers.key?(k) ? "#{headers[k]}, #{v}" : v
    end

    # A response block: `res <id> <status> <url> <reason>` and `h` lines.
    def parse_response_block(lines)
      out = { id: 0, status: 0, url: "", status_text: "", headers: {} }
      lines.each do |line|
        if line.start_with?("res ")
          parts = line[4..].split(/ /, 4)
          out[:id] = parts[0].to_i
          out[:status] = parts[1].to_i
          out[:url] = parts[2].to_s
          out[:status_text] = parts[3].to_s
        elsif line.start_with?("h ")
          add_header(out[:headers], line[2..])
        end
      end
      out
    end

    def body_line(lines)
      l = lines.find { |x| x.start_with?("body ") }
      l && unb64(l[5..])
    end

    def field(parts, key)
      parts.each { |p| return p[(key.length + 1)..] if p.start_with?("#{key}=") }
      nil
    end

    # Split a `vs_net_poll` body into events: hashes with a :type.
    def parse_stream(lines)
      out = []
      lines.each do |line|
        if line.start_with?("h ")
          last = out.last
          add_header(last[:headers], line[2..]) if last && %i[req res].include?(last[:type])
          next
        end
        if line.start_with?("body ")
          last = out.last
          last[:body] = unb64(line[5..]) if last && last[:type] == :req
          next
        end
        parts = line.split(/ /, -1)
        num = ->(i) { parts[i].to_s.match?(/\A\d+\z/) ? parts[i].to_i : 0 }
        text = ->(i) { parts[i].to_s }
        utf = ->(s) { unb64(s).force_encoding(Encoding::UTF_8).scrub }
        ev = case parts.first
             when "req"
               { type: :req, id: num[1], method: text[2], url: text[3], kind: field(parts, "type") || "other",
                 nav: field(parts, "nav") == "1", main_frame: field(parts, "frame") != "sub", headers: {}, body: nil }
             when "res"
               { type: :res, id: num[1], status: num[2], url: text[3], reason: (parts[4..] || []).join(" "), headers: {} }
             when "fin" then { type: :fin, id: num[1] }
             when "fail" then { type: :fail, id: num[1], error: (parts[2..] || []).join(" ") }
             when "page" then { type: :page, opener: text[1], page: text[2], url: text[3] }
             when "close" then { type: :close, page: text[1] }
             when "crash" then { type: :crash, page: text[1] }
             when "dialog"
               { type: :dialog, page: text[1], id: num[2], kind: text[3], message: utf[text[4]], default: utf[text[5]] }
             when "ev"
               evs = begin
                 JSON.parse(unb64(text[2]))
               rescue JSON::ParserError
                 []
               end
               { type: :ev, page: text[1], events: evs.is_a?(Array) ? evs : [] }
             when "sw"
               info = begin
                 JSON.parse(unb64(text[1]))
               rescue JSON::ParserError
                 {}
               end
               { type: :sw, info: info }
             when "download"
               err = field(parts, "err")
               { type: :download, page: text[1], id: num[2], filename: utf[text[3]], size: num[4], mime: utf[text[5]],
                 url: utf[text[6]], error: err && utf[err] }
             end
        out << ev if ev
      end
      out
    end
  end

  # A URL matcher for routes and waits: an exact URL, a `**` glob, or a pattern.
  class UrlMatcher
    # `m` against the base URL (via the block) when it is a relative glob or URL.
    attr_reader :source

    def initialize(m, &resolve)
      @source = m
      m = TextMatch.check!(m)
      if TextMatch.regex?(m)
        @re = TextMatch.to_regexp(m)
      else
        pattern = m.start_with?("*") || m.include?("://") ? m : resolve.call(m)
        if pattern.match?(/[*{]/)
          @re = Regexp.new(Navigation.glob_to_regex(pattern))
        else
          @exact = pattern
        end
      end
    rescue RegexpError => e
      raise UsageError, "bad URL pattern #{m.inspect}: #{e.message}"
    end

    def match?(url)
      return @exact == url if @exact

      @re.match?(url)
    end
  end

  # A request a page made (any kind: documents, scripts, images, fetch, XHR).
  class Request
    attr_reader :id, :url, :method, :headers, :resource_type, :wire, :session_id
    attr_accessor :response, :failure, :redirected_from, :redirected_to

    def initialize(id:, url:, method:, headers:, post_data:, resource_type:, navigation:, main_frame:, wire:, session_id:)
      @id = id
      @url = url
      @method = method
      @headers = headers
      @post_data = post_data
      @resource_type = resource_type
      @navigation = navigation
      @main_frame = main_frame
      @wire = wire
      @session_id = session_id
      @response = nil
      @failure = nil
      @redirected_from = nil
      @redirected_to = nil
    end

    def header(name)
      headers[name.to_s.downcase]
    end

    alias header_value header

    # The request body, as text.
    def post_data
      @post_data&.dup&.force_encoding(Encoding::UTF_8)
    end

    def post_data_buffer
      @post_data
    end

    def post_data_json
      d = post_data
      d && JSON.parse(d)
    end

    def navigation_request?
      @navigation
    end
    alias is_navigation_request navigation_request?

    def main_frame?
      @main_frame
    end

    def inspect
      "#<Testsurfer::Request #{method} #{url}>"
    end
  end

  # A response to a request.
  class Response
    attr_reader :id, :url, :status, :status_text, :headers, :request

    def initialize(id:, url:, status:, status_text:, headers:, request:, from_service_worker: false, body: nil)
      @id = id
      @url = url
      @status = status
      @status_text = status_text
      @headers = headers
      @request = request
      @from_service_worker = from_service_worker
      @body = body
    end

    # Status in the 2xx range.
    def ok
      (200..299).cover?(status)
    end
    alias ok? ok

    def header(name)
      headers[name.to_s.downcase]
    end
    alias header_value header

    # A service worker built or took the response.
    def from_service_worker?
      @from_service_worker
    end
    alias from_service_worker from_service_worker?

    # The body as the proxy delivered it (binary String).
    def body
      return @body if @body

      req = Wire::Request.new("vs_net_body").arg(id).flag_value("session", request.session_id)
      Net.body_line(request.wire.call(req).body) || "".b
    end

    def text
      body.dup.force_encoding(Encoding::UTF_8)
    end

    def json
      JSON.parse(text)
    rescue JSON::ParserError => e
      raise UsageError, "response.json: #{e.message}"
    end

    def inspect
      "#<Testsurfer::Response #{status} #{url}>"
    end
  end

  # A held request a route handler decides: fulfill, continue, abort, or fall back.
  class Route
    attr_reader :request

    def initialize(request, fallthrough = {})
      @request = request
      @state = :pending
      @fallthrough = fallthrough
      @lock = Mutex.new
    end

    def settled
      @lock.synchronize { @state }
    end

    def fallthrough
      @lock.synchronize { @fallthrough }
    end

    # Answer with a response; the request never reaches the network.
    # status: (200), headers: {}, content_type:, body: (String), json:
    # (any value, as JSON), path: (a file), response: (from `fetch`, to
    # pass on or change).
    def fulfill(status: nil, headers: nil, content_type: nil, body: nil, json: nil, path: nil, response: nil)
      take!
      h = {}
      b = "".b
      if response
        h = response.headers.reject { |k, _| %w[content-length content-encoding transfer-encoding].include?(k) }
        status ||= response.status
        b = response.body
      end
      (headers || {}).each { |k, v| h[k.to_s.downcase] = v.to_s }
      if !json.nil?
        b = JSON.generate(json)
        content_type ||= "application/json"
      elsif path
        b = File.binread(path)
      elsif body
        b = body
      end
      h["content-type"] = content_type if content_type
      req = call("vs_net_fulfill").flag_value("status", status || 200)
      req.flag_value("headers", Net.header_lines(h)) unless h.empty?
      req.flag_value("body-b64", Net.b64(b)) unless b.empty?
      request.wire.call(req)
      nil
    end

    # Send the request on, with overrides applied: url:, method:, headers:, post_data:.
    def continue(url: nil, method: nil, headers: nil, post_data: nil)
      take!
      o = merged(url: url, method: method, headers: headers, post_data: post_data)
      request.wire.call(with_overrides(call("vs_net_continue"), o))
      nil
    end
    alias continue_ continue

    # Fail the request (`failed` by default, or e.g. `connectionrefused`).
    def abort(error_code = nil)
      take!
      request.failure = error_code || "failed"
      request.wire.call(call("vs_net_abort").flag_value("error", error_code || "failed"))
      nil
    end

    # Let the next matching handler decide, or the network; overrides carry over.
    def fallback(url: nil, method: nil, headers: nil, post_data: nil)
      @lock.synchronize do
        raise UsageError, "Route is already handled!" unless @state == :pending

        @state = :fell_back
      end
      m = merged(url: url, method: method, headers: headers, post_data: post_data)
      @lock.synchronize { @fallthrough = m }
      nil
    end

    # Perform the request (with overrides) and return its response,
    # without delivering it: the handler then fulfills with it, or changes it.
    def fetch(url: nil, method: nil, headers: nil, post_data: nil)
      o = merged(url: url, method: method, headers: headers, post_data: post_data)
      resp = request.wire.call(with_overrides(call("vs_net_fetch"), o))
      p = Net.parse_response_block(resp.body)
      Response.new(id: request.id, url: p[:url], status: p[:status], status_text: p[:status_text], headers: p[:headers],
                   request: request, body: Net.body_line(resp.body) || "".b)
    end

    private

    def take!
      @lock.synchronize do
        raise UsageError, "Route is already handled!" unless @state == :pending

        @state = :decided
      end
    end

    def call(primitive)
      Wire::Request.new(primitive).arg(request.id).flag_value("session", request.session_id)
    end

    def merged(url:, method:, headers:, post_data:)
      base = fallthrough
      {
        url: url || base[:url],
        method: method || base[:method],
        headers: headers ? headers.to_h { |k, v| [k.to_s.downcase, v.to_s] } : base[:headers],
        post_data: post_data || base[:post_data]
      }
    end

    def with_overrides(req, o)
      req.flag_value("url", o[:url]) if o[:url]
      req.flag_value("method", o[:method]) if o[:method]
      req.flag_value("headers", Net.header_lines(o[:headers])) if o[:headers]
      req.flag_value("body-b64", Net.b64(o[:post_data])) if o[:post_data]
      req
    end
  end
end
