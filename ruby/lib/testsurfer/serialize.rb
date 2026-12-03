# frozen_string_literal: true

require "json"
require "time"

module Testsurfer
  # Values between Ruby and the page, in the page engine's tagged form
  # (vibesurfer `engine/src/serialize.js`): JSON, with `{ "$t" => tag, "v" => ... }`
  # for what JSON cannot say (undefined, NaN, dates, maps, handles).
  module Serialize
    HANDLE_KEY = "$handle"
    RAW_KEY = "$js"

    module_function

    # Encode an argument for the page. Times become dates, regexps
    # become RegExps, NaN and the infinities stay what they are, and a
    # JSHandle passes the page value it holds.
    def encode(v)
      case v
      when Array then v.map { |x| encode(x) }
      when Hash
        if v.size == 1
          key, val = v.first
          return { "$t" => "h", "v" => val } if key.to_s == HANDLE_KEY && val.is_a?(Integer)
          return val if key.to_s == RAW_KEY
        end
        { "$t" => "o", "v" => v.each_with_object({}) { |(k, x), o| o[k.to_s] = encode(x) } }
      when JSHandle then { "$t" => "h", "v" => v.id }
      when Time then { "$t" => "d", "v" => v.utc.iso8601(3) }
      when Regexp then { "$t" => "r", "v" => [v.source, TextMatch.js_flags(v)] }
      when Float
        if v.nan? then { "$t" => "n", "v" => "NaN" }
        elsif v.infinite? then { "$t" => "n", "v" => v.positive? ? "Infinity" : "-Infinity" }
        else v
        end
      when Symbol then v.to_s
      when String, Integer, true, false, nil then v
      else
        return v.to_h.then { |h| encode(h) } if v.respond_to?(:to_h)

        v.to_s
      end
    end

    # Decode a value from the page. What JSON cannot hold comes back as
    # its nearest JSON form: undefined, NaN and the infinities as nil,
    # dates as ISO strings, regexps as `/source/flags`, maps as hashes
    # (or `[key, value]` pairs when a key is not a string), sets as
    # arrays, DOM nodes and windows as empty hashes (as Playwright does).
    def decode(v)
      case v
      when Array then v.map { |x| decode(x) }
      when Hash
        tag = v["$t"]
        inner = v["v"]
        case tag
        when nil then v.transform_values { |x| decode(x) }
        when "u" then nil
        when "n" then inner == "-0" ? -0.0 : nil
        when "b", "d", "url" then inner
        when "r" then "/#{inner[0]}/#{inner[1]}"
        when "e" then { "name" => inner && inner["name"], "message" => inner && inner["message"] }
        when "node", "win", "cyc" then {}
        when "map"
          pairs = (inner || []).map { |p| [decode(p[0]), decode(p[1])] }
          pairs.all? { |k, _| k.is_a?(String) } ? pairs.to_h : pairs
        when "set" then (inner || []).map { |x| decode(x) }
        when "o" then (inner || {}).transform_values { |x| decode(x) }
        else v
        end
      else v
      end
    end

    # A string literal for a JavaScript expression.
    def js_string(s)
      JSON.generate(s.to_s)
    end
  end

  # JavaScript values JSON has no form for, as `evaluate` arguments:
  # `page.evaluate("({ d }) => d.getUTCFullYear()", arg: { d: Testsurfer::JS.date_ms(0) })`.
  # A Ruby Time, Regexp, NaN or Infinity converts by itself.
  module JS
    module_function

    def raw(tagged)
      { Serialize::RAW_KEY => tagged }
    end

    # `undefined`.
    def undefined
      raw({ "$t" => "u" })
    end

    # A Date at `ms` milliseconds since the epoch.
    def date_ms(ms)
      raw({ "$t" => "d", "v" => Time.at(Rational(ms, 1000)).utc.iso8601(3) })
    end

    # A Date from an ISO 8601 string.
    def date(iso)
      raw({ "$t" => "d", "v" => iso })
    end

    # A BigInt from its decimal digits.
    def bigint(digits)
      raw({ "$t" => "b", "v" => digits.to_s })
    end

    # A RegExp with JavaScript source and flags.
    def regex(source, flags = "")
      raw({ "$t" => "r", "v" => [source, flags] })
    end

    # NaN, Infinity or -Infinity.
    def number(v)
      Serialize.encode(v.to_f).then { |e| e.is_a?(Hash) ? raw(e) : e }
    end
  end
end
