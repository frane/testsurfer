# frozen_string_literal: true

module Testsurfer
  # The error every call raises. The message reads like Playwright's for
  # the same failure, so a failure looks the same in Ruby, Rust and Node.
  # `kind` says what went wrong; each kind also has its own subclass.
  class Error < StandardError
    def kind
      :error
    end
  end

  # An action or wait ran out of time.
  class TimeoutError < Error
    def kind = :timeout
  end

  # A one-element operation matched more than one element.
  class StrictModeError < Error
    def kind = :strict_mode
  end

  # A web-first assertion did not hold before its timeout.
  class AssertionError < Error
    def kind = :assertion
  end

  # Code in the page threw.
  class JavaScriptError < Error
    def kind = :page
  end

  # The page navigated away while the call ran.
  class ContextDestroyedError < Error
    def kind = :context_destroyed
  end

  # vibesurfer answered with an error envelope (`! CODE args`).
  class DaemonError < Error
    attr_reader :code, :args

    def initialize(code, args = [])
      @code = code.to_s
      @args = args
      super(args.empty? ? "vibesurfer error: #{code}" : "vibesurfer error: #{code} #{args.join(' ')}")
    end

    def kind = :daemon
  end

  # A reply this client could not read.
  class ProtocolError < Error
    def kind = :daemon
  end

  # The daemon could not be found, started or reached.
  class ConnectionError < Error
    def kind = :connection
  end

  # The call was used wrongly (bad arguments, a closed page).
  class UsageError < Error
    def kind = :usage
  end

  # The daemon error code of `e`, when it is a daemon error envelope.
  def self.daemon_code(e)
    e.is_a?(DaemonError) ? e.code : nil
  end
end
