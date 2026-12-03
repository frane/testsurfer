# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # A response to an API request, body included.
  class APIResponse
    attr_reader :status, :status_text, :url, :headers, :body

    def initialize(status:, status_text:, url:, headers:, body:)
      @status = status
      @status_text = status_text
      @url = url
      @headers = headers
      @body = body
    end

    # 2xx.
    def ok
      (200..299).cover?(status)
    end
    alias ok? ok

    def text
      body.dup.force_encoding(Encoding::UTF_8)
    end

    def json
      JSON.parse(text)
    rescue JSON::ParserError => e
      raise UsageError, "apiResponse.json: #{e.message}"
    end

    def inspect
      "#<Testsurfer::APIResponse #{status} #{url}>"
    end
  end

  # API requests (Playwright's APIRequestContext): HTTP from the daemon
  # (`vs_request`), which follows redirects and keeps cookies.
  # `page.request` and `context.request` share the context's jar with its
  # pages, both ways; `Testsurfer.request.new_context` has a jar of its own.
  class APIRequestContext
    @jar_seq = 0
    @jar_lock = Mutex.new

    def self.next_jar
      @jar_lock.synchronize { @jar_seq += 1 }
    end

    # jar: [:context, ctx] or [:named, name].
    def initialize(browser, jar:, base_url: nil, extra_http_headers: {}, owns_browser: false)
      @browser = browser
      @jar = jar
      @base_url = base_url
      @extra_headers = extra_http_headers.to_h.map { |k, v| [k.to_s, v.to_s] }
      @owns_browser = owns_browser
    end

    # Send a request. headers:, data: (raw body; a Hash or Array goes as
    # JSON), json:, form: (fields, URL-encoded), max_redirects: (default
    # 20; 0 returns the first response), params: (query string).
    def fetch(url, method: "GET", headers: {}, data: nil, json: nil, form: nil, max_redirects: nil, params: nil, timeout: nil) # rubocop:disable Lint/UnusedMethodArgument
      url = Testsurfer.resolve_against(@base_url, url.to_s)
      url = "#{url}#{url.include?('?') ? '&' : '?'}#{APIRequestContext.encode_form(params)}" if params && !params.empty?
      hdrs = @extra_headers.dup
      body = data
      if data.is_a?(Hash) || data.is_a?(Array)
        json = data
        body = nil
      end
      if !json.nil?
        hdrs << ["content-type", "application/json"]
        body = JSON.generate(json)
      elsif form && !form.empty?
        hdrs << ["content-type", "application/x-www-form-urlencoded"]
        body = APIRequestContext.encode_form(form)
      end
      headers.each do |k, v|
        hdrs.reject! { |n, _| n.casecmp?(k.to_s) }
        hdrs << [k.to_s, v.to_s]
      end
      spec = { "method" => method.to_s.upcase, "url" => url, "headers" => hdrs }
      spec["body"] = Base64.strict_encode64(body.to_s.b) unless body.nil?
      spec["maxRedirects"] = max_redirects unless max_redirects.nil?
      req = Wire::Request.new("vs_request").arg("fetch").arg(Base64.strict_encode64(JSON.generate(spec)))
      kind, who = @jar
      if kind == :context
        req.flag_value("session", who.session_id).flag_value("page", who.jar_page)
      else
        req.flag_value("session", @browser.session_id).flag_value("jar", who)
      end
      resp = @browser.wire.call(req)
      block = Net.parse_response_block(resp.body)
      APIResponse.new(status: block[:status], status_text: block[:status_text], url: block[:url], headers: block[:headers],
                      body: Net.body_line(resp.body) || "".b)
    end

    def get(url, **opts)
      fetch(url, **opts, method: "GET")
    end

    def head(url, **opts)
      fetch(url, **opts, method: "HEAD")
    end

    def post(url, **opts)
      fetch(url, **opts, method: "POST")
    end

    def put(url, **opts)
      fetch(url, **opts, method: "PUT")
    end

    def patch(url, **opts)
      fetch(url, **opts, method: "PATCH")
    end

    def delete(url, **opts)
      fetch(url, **opts, method: "DELETE")
    end

    # The jar's cookies (a request context has no storage of its own).
    def storage_state(path: nil)
      kind, who = @jar
      cookies = if kind == :context
                  who.cookies
                else
                  resp = @browser.wire.call(Wire::Request.new("vs_request").arg("jar").arg(who).arg("list"))
                  Cookies.from_wire(JSON.parse(resp.body.first || "[]"))
                end
      state = { "cookies" => cookies, "origins" => [] }
      StorageState.save(state, path) if path
      state
    end

    # Drop the jar (and the browser `new_context` launched).
    def dispose
      kind, who = @jar
      if kind == :named
        begin
          @browser.wire.call(Wire::Request.new("vs_request").arg("jar").arg(who).arg("drop"))
        rescue Error
          nil
        end
      end
      @browser.close if @owns_browser
      nil
    end

    def set_named_cookies(name, cookies)
      list = cookies.map { |c| Cookies.wire_of(c.transform_keys(&:to_s)) }
      @browser.wire.call(Wire::Request.new("vs_request").arg("jar").arg(name).arg("set").arg(Base64.strict_encode64(JSON.generate(list))))
    end

    def self.percent(s)
      s.to_s.b.each_byte.map do |b|
        c = b.chr
        if c.match?(/[A-Za-z0-9\-_.~]/) then c
        elsif c == " " then "+"
        else format("%%%02X", b)
        end
      end.join
    end

    def self.encode_form(fields)
      fields.map { |k, v| "#{percent(k)}=#{percent(v)}" }.join("&")
    end
  end

  # `Testsurfer.request.new_context(base_url: ...)`: API requests with a jar of their own.
  module APIRequest
    module_function

    def new_context(base_url: nil, extra_http_headers: {}, storage_state: nil)
      browser = Browser.launch(base_url: base_url)
      name = "api-#{Process.pid}-#{APIRequestContext.next_jar}"
      ctx = APIRequestContext.new(browser, jar: [:named, name], base_url: base_url, extra_http_headers: extra_http_headers,
                                           owns_browser: true)
      ctx.set_named_cookies(name, StorageState.coerce(storage_state)["cookies"]) if storage_state
      return ctx unless block_given?

      begin
        yield ctx
      ensure
        ctx.dispose
      end
    end
  end

  def self.request
    APIRequest
  end
end
