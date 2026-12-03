# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # Context and media emulation: Playwright's context options, done by
  # the daemon (`vs_emulate`). The page side runs at each document's
  # start; headers, credentials, offline and script policy are done by
  # the session's proxy.
  module Emulation
    module_function

    def geolocation(g)
      h = g.to_h.transform_keys(&:to_s)
      { "latitude" => h["latitude"].to_f, "longitude" => h["longitude"].to_f, "accuracy" => (h["accuracy"] || 0).to_f }
    end

    def headers(h)
      h.to_h { |k, v| [k.to_s.downcase, v.to_s] }
    end

    def credentials(c)
      h = c.to_h.transform_keys(&:to_s)
      { "username" => h["username"].to_s, "password" => h["password"].to_s, "origin" => h["origin"] }
    end
  end

  class BrowserContext
    def emulate(cfg)
      return nil if cfg.empty?

      req = Wire::Request.new("vs_emulate").arg(Base64.strict_encode64(JSON.generate(cfg))).flag_value("session", session_id)
      wire.call(req)
      nil
    end

    # Fail every request, and report `navigator.onLine` false, while `offline`.
    def set_offline(offline)
      emulate({ "offline" => offline ? true : false })
    end

    # The position `navigator.geolocation` reports ({ latitude:, longitude:, accuracy: }); nil makes it unavailable.
    def set_geolocation(geolocation)
      emulate({ "geolocation" => geolocation && Emulation.geolocation(geolocation) })
    end

    # Grant permissions (`geolocation`, `notifications`, ...), as `navigator.permissions` reports them.
    def grant_permissions(permissions, origin: nil) # rubocop:disable Lint/UnusedMethodArgument
      all = granted.dup
      Array(permissions).each { |p| all << p.to_s unless all.include?(p.to_s) }
      granted.replace(all)
      emulate({ "permissions" => all })
    end

    def clear_permissions
      granted.clear
      emulate({ "permissions" => [] })
    end

    # Headers every request of the context carries.
    def set_extra_http_headers(headers)
      emulate({ "extraHTTPHeaders" => Emulation.headers(headers) })
    end

    # Credentials for HTTP authentication ({ username:, password:, origin: }); nil stops sending them.
    def set_http_credentials(credentials)
      emulate({ "httpCredentials" => credentials && Emulation.credentials(credentials) })
    end
  end

  class Page
    # Emulate media features for this page (`page.emulateMedia`): media:,
    # color_scheme:, reduced_motion:, forced_colors:, contrast:.
    def emulate_media(media: nil, color_scheme: nil, reduced_motion: nil, forced_colors: nil, contrast: nil)
      cfg = { "media" => media, "colorScheme" => color_scheme, "reducedMotion" => reduced_motion,
              "forcedColors" => forced_colors, "contrast" => contrast }.compact.transform_values(&:to_s)
      return nil if cfg.empty?

      id = ensure_open
      req = Wire::Request.new("vs_emulate").arg(Base64.strict_encode64(JSON.generate(cfg)))
                         .flag_value("session", session_id).flag_value("page", id)
      wire.call(req)
      nil
    end
  end
end
