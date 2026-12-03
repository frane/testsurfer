# frozen_string_literal: true

require "socket"

module Testsurfer
  # The line protocol to the vibesurfer daemon.
  #
  # A request is one line; a response is optional `? warning` lines, an
  # envelope (`@<token>` or `! CODE args`), body lines, and a blank line.
  # A connection carries one request at a time, so calls take a
  # connection from a pool: a call the daemon blocks on (a locator wait)
  # never holds up the others.
  module Wire
    # How long a request may go unanswered: above the daemon's own 60 s
    # cap on any wait, so a timeout here means the daemon is stuck.
    REQUEST_TIMEOUT = 70

    # One request: a primitive, positional arguments and `--flags`.
    # Flags encode in name order, as vs-protocol's BTreeMap does.
    class Request
      attr_reader :primitive, :args, :flags

      def initialize(primitive)
        @primitive = primitive
        @args = []
        @flags = {}
      end

      def arg(value)
        @args << value.to_s
        self
      end

      def flag(name)
        @flags[name.to_s] = nil
        self
      end

      def flag_value(name, value)
        @flags[name.to_s] = value.to_s
        self
      end

      def encode
        out = +primitive.to_s
        args.each { |a| out << " " << Wire.quote_arg(Wire.escape(a)) }
        flags.keys.sort.each do |k|
          out << " --" << k
          v = flags[k]
          out << "=" << Wire.quote_arg(Wire.escape(v)) unless v.nil?
        end
        out << "\n"
      end

      def to_s
        encode.chomp
      end
    end

    ESCAPES = { "\\" => "\\\\", '"' => '\\"', "\n" => "\\n", "\r" => "\\r", "\t" => "\\t" }.freeze

    def self.escape(s)
      s = s.to_s
      return s unless s.match?(/[\\"\n\r\t]/)

      s.gsub(/[\\"\n\r\t]/) { |c| ESCAPES[c] }
    end

    def self.quote_arg(escaped)
      escaped.empty? || escaped.match?(/[ \t]/) ? "\"#{escaped}\"" : escaped
    end

    # Split a line on spaces outside double quotes (an error envelope's args).
    def self.tokens(s)
      out = []
      cur = +""
      quoted = false
      started = false
      s.each_char do |c|
        if c == '"'
          quoted = !quoted
          cur << c
          started = true
        elsif !quoted && (c == " " || c == "\t")
          out << cur if started
          cur = +""
          started = false
        else
          cur << c
          started = true
        end
      end
      out << cur if started
      out.map { |t| t.length >= 2 && t.start_with?('"') && t.end_with?('"') ? t[1..-2] : t }
    end

    # One answer from the daemon.
    class Response
      attr_accessor :token, :warnings, :body

      def initialize(token: "", warnings: [], body: [])
        @token = token
        @warnings = warnings
        @body = body
      end

      # The JSON of a `result=` line.
      def result_line
        body.each { |l| return l.delete_prefix("result=") if l.start_with?("result=") }
        nil
      end

      # The lines after the `result=` line.
      def after_result
        i = body.index { |l| l.start_with?("result=") }
        i ? body[(i + 1)..] : []
      end
    end

    # Parse a whole response (lines without their newlines) into a
    # Response, or raise the error its envelope names.
    def self.parse_response(lines)
      resp = Response.new
      envelope = nil
      lines.each do |line|
        if envelope.nil?
          next if line.empty?

          if line.start_with?("?")
            resp.warnings << line[1..].strip
            next
          end
          if line.start_with?("@")
            envelope = :ok
            resp.token = line[1..].strip
          elsif line.start_with?("!")
            parts = tokens(line[1..])
            raise DaemonError.new(parts.first.to_s, parts[1..] || [])
          else
            raise ProtocolError, "vibesurfer sent #{line.inspect}: not an envelope"
          end
          next
        end
        resp.body << line
      end
      raise ConnectionError, "vibesurfer sent no envelope" if envelope.nil?

      resp
    end

    # One connection to the daemon.
    class Conn
      def self.open(address)
        io = if Gem.win_platform?
               File.open(address, "r+b")
             else
               UNIXSocket.new(address)
             end
        new(io)
      rescue SystemCallError, IOError => e
        raise ConnectionError, "vibesurfer daemon: #{e.message}"
      end

      def initialize(io)
        @io = io
        @io.binmode
        @io.sync = true
        @buf = +"".b
      end

      def close
        @io.close
      rescue IOError
        nil
      end

      # Send `line`; read until the blank line that ends the answer.
      def round_trip(line, deadline)
        @io.write(line)
        lines = []
        seen_envelope = false
        loop do
          l = read_line(deadline)
          if !seen_envelope
            next if l.empty?

            if l.start_with?("?")
              lines << l
              next
            end
            seen_envelope = true
            lines << l
            next
          end
          break if l.empty?

          lines << l
        end
        Wire.parse_response(lines)
      end

      private

      def read_line(deadline)
        loop do
          if (i = @buf.index("\n"))
            raw = @buf.slice!(0, i + 1)
            return raw.chomp.force_encoding(Encoding::UTF_8)
          end
          fill(deadline)
        end
      end

      def fill(deadline)
        if Gem.win_platform?
          chunk = @io.readpartial(65_536)
        else
          begin
            chunk = @io.read_nonblock(65_536)
          rescue IO::WaitReadable
            left = deadline - Process.clock_gettime(Process::CLOCK_MONOTONIC)
            raise Timeout, "no answer" if left <= 0 || IO.select([@io], nil, nil, left).nil?

            retry
          end
        end
        @buf << chunk
      rescue EOFError
        raise ConnectionError, "vibesurfer daemon closed the connection"
      rescue SystemCallError, IOError => e
        raise ConnectionError, "vibesurfer daemon: #{e.message}"
      end

      class Timeout < StandardError; end
    end

    # A pool of connections to one daemon.
    class Pool
      attr_reader :address

      def initialize(address)
        @address = address
        @idle = []
        @lock = Mutex.new
      end

      # Send `req` and wait for its answer. An error envelope raises a DaemonError.
      def call(req)
        line = req.encode
        conn = @lock.synchronize { @idle.pop } || Conn.open(@address)
        deadline = Process.clock_gettime(Process::CLOCK_MONOTONIC) + REQUEST_TIMEOUT
        begin
          resp = conn.round_trip(line, deadline)
        rescue DaemonError
          # An error envelope leaves the connection usable.
          @lock.synchronize { @idle << conn }
          raise
        rescue Conn::Timeout
          conn.close
          raise ConnectionError, "vibesurfer daemon did not answer #{req.primitive} within #{REQUEST_TIMEOUT}s"
        rescue StandardError
          # Anything else may leave half a response on it: drop it.
          conn.close
          raise
        end
        @lock.synchronize { @idle << conn }
        resp
      end

      def close
        conns = @lock.synchronize { @idle.slice!(0..) }
        conns.each(&:close)
      end

      # Whether a connection can be opened at all.
      def self.reachable?(address)
        Conn.open(address).close
        true
      rescue ConnectionError
        false
      end
    end

    # The daemon's socket path on Unix: `$HOME/.vibesurfer/daemon.sock`.
    # On Windows the pipe name is a hash of that path; only `vs socket` knows it.
    def self.default_address
      return nil if Gem.win_platform?

      home = ENV["HOME"]
      return nil if home.nil? || home.empty?

      File.join(home, ".vibesurfer", "daemon.sock")
    end
  end
end
