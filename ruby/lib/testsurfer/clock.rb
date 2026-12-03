# frozen_string_literal: true

require "base64"
require "json"

module Testsurfer
  # Playwright's Clock: fake time in the page, done by the daemon (`vs_clock`).
  # A time is Unix milliseconds (Integer), a Time, or an ISO 8601 string;
  # a span is milliseconds, or a string such as "01:00" or "02:34:10".
  class Clock
    def initialize(page: nil, context: nil)
      @page = page
      @context = context
    end

    # `2024-02-02T08:00:00Z` (or with an offset or fraction) as Unix milliseconds.
    def self.iso_millis(s)
      date, rest = s.split("T", 2)
      rest ||= "00:00:00Z"
      y, mo, d = date.split("-").map { |p| Integer(p, 10) }
      return nil if d.nil?

      if rest.end_with?("Z")
        time = rest[0...-1]
        offset = 0
      elsif (i = rest.rindex(/[+-]/))
        time = rest[0...i]
        sign = rest[i] == "-" ? -1 : 1
        hm = rest[(i + 1)..].split(":")
        offset = sign * (Integer(hm[0], 10) * 60 + (hm[1] ? Integer(hm[1], 10) : 0))
      else
        time = rest
        offset = 0
      end
      h, mi, sec = time.split(":")
      days = Time.utc(y, mo, d).to_i / 86_400
      ms = (Float(sec || "0") * 1000).round
      (((days * 24 + Integer(h, 10)) * 60 + Integer(mi || "0", 10) - offset) * 60_000) + ms
    rescue ArgumentError, TypeError
      nil
    end

    def self.millis(t)
      case t
      when Integer then t
      when Time then (t.to_r * 1000).to_i
      when String then iso_millis(t) || raise(UsageError, "clock: not a time: #{t.inspect}")
      else raise UsageError, "clock: not a time: #{t.inspect}"
      end
    end

    def self.span_ms(s)
      return s.to_i if s.is_a?(Numeric)

      ms = 0
      s.to_s.split(":").each do |p|
        ms = ms * 60 + Integer(p.strip, 10)
      rescue ArgumentError
        raise UsageError, "clock: not a duration: #{s.inspect}"
      end
      ms * 1000
    end

    # Fake Date, timers, animation frames and performance.now, from `time` (now by default).
    def install(time: nil)
      op = { "kind" => "install" }
      op["time"] = Clock.millis(time) unless time.nil?
      run(op)
    end

    # Jump ahead, firing each due timer at most once.
    def fast_forward(ticks)
      run({ "kind" => "fastForward", "ms" => Clock.span_ms(ticks) })
    end

    # Advance, firing every timer that comes due on the way.
    def run_for(ticks)
      run({ "kind" => "runFor", "ms" => Clock.span_ms(ticks) })
    end

    # Advance to `time`, firing timers on the way, and stop the clock there.
    def pause_at(time)
      run({ "kind" => "pauseAt", "time" => Clock.millis(time) })
    end

    # Let a paused clock run again.
    def resume
      run({ "kind" => "resume" })
    end

    # `Date.now()` and `new Date()` always answer `time`; timers run as usual.
    def set_fixed_time(time)
      run({ "kind" => "fixed", "time" => Clock.millis(time) })
    end

    # Change the wall-clock time without firing timers.
    def set_system_time(time)
      run({ "kind" => "system", "time" => Clock.millis(time) })
    end

    private

    def run(op)
      arg = Base64.strict_encode64(JSON.generate(op))
      if @page
        id = @page.ensure_open
        @page.wire.call(Wire::Request.new("vs_clock").arg(arg).flag_value("session", @page.session_id).flag_value("page", id))
      else
        @context.wire.call(Wire::Request.new("vs_clock").arg(arg).flag_value("session", @context.session_id))
      end
      nil
    end
  end
end
