# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # Cookies of a context, read and written in the engine's jar
  # (`vs_cookies`), HttpOnly ones included. A cookie is a hash as
  # Playwright reports one: "name", "value", "domain", "path", "expires"
  # (Unix seconds, -1 for a session cookie), "httpOnly", "secure", "sameSite".
  module Cookies
    module_function

    def same_site(s)
      case s.to_s.downcase
      when "strict" then "Strict"
      when "lax" then "Lax"
      else "None"
      end
    end

    # The daemon's jar JSON as Playwright cookies.
    def from_wire(list)
      (list || []).map do |c|
        {
          "name" => c["name"].to_s, "value" => c["value"].to_s, "domain" => c["domain"].to_s,
          "path" => c["path"].to_s.empty? ? "/" : c["path"].to_s,
          "expires" => c["expires_unix"].is_a?(Integer) ? c["expires_unix"] : -1,
          "httpOnly" => c["http_only"] == true, "secure" => c["secure"] == true, "sameSite" => same_site(c["same_site"])
        }
      end
    end

    # A Playwright cookie as the daemon's jar takes it.
    def wire_of(c)
      h = { "name" => c["name"], "value" => c["value"], "domain" => c["domain"], "path" => c["path"],
            "secure" => c["secure"] == true, "http_only" => c["httpOnly"] == true }
      h["expires_unix"] = c["expires"] if c["expires"].is_a?(Numeric) && c["expires"].positive?
      h["same_site"] = c["sameSite"] if c["sameSite"]
      h
    end

    # The scheme, lowercase host and path of a URL.
    def url_parts(url)
      scheme, rest = url.to_s.split("://", 2)
      return nil if rest.nil?

      stop = rest.index(%r{[/?#]}) || rest.length
      authority = rest[0...stop]
      host = authority.include?("@") ? authority.rpartition("@").last : authority
      host = host.start_with?("[") ? host[0..(host.index("]") || -1)] : host.split(":").first.to_s
      path_end = (i = rest[stop..].index(/[?#]/)) ? stop + i : rest.length
      path = stop == path_end ? "/" : rest[stop...path_end]
      [scheme.downcase, host.downcase, path]
    end

    # A cookie to add (with `url`, or `domain` and `path`) in wire form.
    def to_wire(c)
      c = c.to_h.transform_keys(&:to_s)
      parts = c["url"] && url_parts(c["url"])
      domain = c["domain"] || parts&.at(1)
      raise UsageError, "browserContext.addCookies: a cookie needs url or domain" if domain.nil?

      path = c["path"] || (parts ? parts[2][0..(parts[2].rindex("/") || 0)] : "/")
      path = "/" if path.empty?
      expires = c["expires"]
      secure = c.key?("secure") ? c["secure"] == true : (parts && parts[0] == "https") || false
      h = { "name" => c["name"].to_s, "value" => c["value"].to_s, "domain" => domain, "path" => path,
            "secure" => secure, "http_only" => (c["httpOnly"] || c["http_only"]) == true }
      h["expires_unix"] = expires.to_i if expires.is_a?(Numeric) && expires.positive?
      ss = c["sameSite"] || c["same_site"]
      h["same_site"] = ss.to_s if ss
      h
    end

    # Whether `c` goes with a request to `url` (RFC 6265 domain, path and secure rules).
    def goes_with?(c, url)
      parts = url_parts(url)
      return false if parts.nil?

      scheme, host, path = parts
      d = c["domain"].downcase
      domain_ok = d.start_with?(".") ? (host == d[1..] || host.end_with?(d)) : host == d
      cp = c["path"]
      path_ok = path == cp || (path.start_with?(cp) && (cp.end_with?("/") || path[cp.length..].start_with?("/")))
      loopback = %w[localhost 127.0.0.1 [::1]].include?(host)
      expired = c["expires"].positive? && c["expires"] < Time.now.to_i
      domain_ok && path_ok && !(c["secure"] && scheme != "https" && !loopback) && !expired
    end
  end

  class BrowserContext
    # Add cookies to the context's jar: hashes with name:, value:, and url:
    # or domain: and path:; optional expires:, httpOnly:, secure:, sameSite:.
    def add_cookies(cookies)
      jar("set", cookies.map { |c| Cookies.to_wire(c) })
      nil
    end

    # The context's cookies, HttpOnly included; with `urls`, only those
    # that go with a request to one of them.
    def cookies(urls = [])
      all = jar("list")
      urls = Array(urls)
      urls.empty? ? all : all.select { |c| urls.any? { |u| Cookies.goes_with?(c, u) } }
    end

    # Remove the cookies matching name:, domain:, path: (all, when none is given).
    def clear_cookies(name: nil, domain: nil, path: nil)
      keep = if name.nil? && domain.nil? && path.nil?
               []
             else
               test = ->(want, v) { want.nil? || (want.is_a?(Regexp) ? want.match?(v) : want == v) }
               jar("list").reject { |c| test.(name, c["name"]) && test.(domain, c["domain"]) && test.(path, c["path"]) }
             end
      jar("clear")
      jar("set", keep.map { |c| Cookies.wire_of(c) }) unless keep.empty?
      nil
    end

    private

    def jar(op, list = nil)
      page = jar_page
      req = Wire::Request.new("vs_cookies").arg(page).arg(op).flag_value("session", session_id)
      req.arg(Base64.strict_encode64(JSON.generate(list))) if list
      resp = wire.call(req)
      parsed = begin
        JSON.parse(resp.body.first || "[]")
      rescue JSON::ParserError
        []
      end
      Cookies.from_wire(parsed.is_a?(Array) ? parsed : [])
    end
  end
end
