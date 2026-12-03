# frozen_string_literal: true

require "base64"
require "digest"
require "json"
require "socket"

# The lab's fixture server (lab/server.mjs), in Ruby so the test process
# owns it: static files from lab/fixtures, the dynamic routes the network
# cases need, and a WebSocket echo. It listens on 127.0.0.1;
# `localhost` on the same port is a second origin of it.
module LabServer
  ROOT = File.expand_path("../../../lab/fixtures", __dir__)
  TYPES = {
    ".html" => "text/html; charset=utf-8", ".js" => "text/javascript", ".css" => "text/css",
    ".json" => "application/json", ".png" => "image/png", ".svg" => "image/svg+xml", ".txt" => "text/plain"
  }.freeze

  module_function

  # The server's origin, e.g. `http://127.0.0.1:53211`, started once per process.
  def origin
    @origin ||= begin
      server = TCPServer.new("127.0.0.1", 0)
      port = server.addr[1]
      Thread.new do
        loop do
          client = server.accept
          Thread.new(client) do |c|
            serve(c)
          rescue StandardError
            nil
          ensure
            c.close unless c.closed?
          end
        end
      end
      "http://127.0.0.1:#{port}"
    end
  end

  def read_request(io)
    line = io.gets
    return nil if line.nil?

    method, path = line.split
    headers = {}
    length = 0
    while (h = io.gets)
      break if h.strip.empty?

      k, v = h.split(":", 2)
      next if v.nil?

      headers[k.strip.downcase] = v.strip
      length = v.strip.to_i if k.strip.casecmp?("content-length")
    end
    io.read(length) if length.positive?
    { method: method, path: path || "/", headers: headers }
  end

  def respond(io, status, headers, body)
    body = body.b
    head = +"HTTP/1.1 #{status}\r\nContent-Length: #{body.bytesize}\r\nConnection: close\r\n"
    headers.each { |k, v| head << "#{k}: #{v}\r\n" }
    head << "\r\n"
    io.write(head)
    io.write(body)
    io.flush
  end

  def json(io, v)
    respond(io, "200 OK", { "content-type" => "application/json", "access-control-allow-origin" => "*" }, JSON.generate(v))
  end

  def serve(io)
    req = read_request(io)
    return if req.nil?
    return websocket(io, req) if req[:headers]["upgrade"].to_s.casecmp?("websocket")

    path = req[:path].split(/[?#]/).first || "/"
    case path
    when "/api/items" then return json(io, { "items" => %w[alpha bravo charlie] })
    when "/api/echo-headers" then return json(io, req[:headers])
    when "/api/slow"
      sleep 0.8
      return json(io, { "slow" => true })
    when "/redirect" then return respond(io, "302 Found", { "location" => "/redirect-2" }, "")
    when "/redirect-2" then return respond(io, "301 Moved Permanently", { "location" => "/network/landed.html" }, "")
    when "/set-cookie"
      return respond(io, "200 OK", { "set-cookie" => "lab=1; Path=/", "content-type" => "text/plain" }, "ok")
    when "/cookies" then return json(io, { "cookie" => req[:headers]["cookie"] || "" })
    when "/download-file"
      return respond(io, "200 OK", { "content-type" => "text/plain", "content-disposition" => "attachment; filename=\"report.txt\"" },
                     "lab report")
    when "/basic-auth"
      if req[:headers]["authorization"] != "Basic #{Base64.strict_encode64('lab:secret')}"
        return respond(io, "401 Unauthorized", { "www-authenticate" => "Basic realm=\"lab\"", "content-type" => "text/plain" }, "no")
      end

      return respond(io, "200 OK", { "content-type" => "text/html" }, "<!doctype html><title>auth</title><p id=\"who\">signed in</p>")
    end
    rel = path.delete_prefix("/")
    return respond(io, "403 Forbidden", {}, "") if rel.split("/").include?("..")

    file = File.join(ROOT, rel)
    file = File.join(file, "index.html") if File.directory?(file)
    if File.file?(file)
      respond(io, "200 OK", { "content-type" => TYPES.fetch(File.extname(file), "application/octet-stream") }, File.binread(file))
    else
      respond(io, "404 Not Found", { "content-type" => "text/plain" }, "not found")
    end
  end

  # A minimal WebSocket echo server (RFC 6455): text frames come back as `echo:<text>`.
  def websocket(io, req)
    key = req[:headers]["sec-websocket-key"].to_s
    accept = Base64.strict_encode64(Digest::SHA1.digest("#{key}258EAFA5-E914-47DA-95CA-C5AB0DC85B11"))
    io.write("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: #{accept}\r\n\r\n")
    send = lambda do |op, data|
      data = data.b
      frame = [0x80 | op].pack("C")
      frame << (data.bytesize < 126 ? [data.bytesize].pack("C") : [126, data.bytesize].pack("Cn"))
      io.write(frame + data)
    end
    loop do
      head = io.read(2)
      return if head.nil? || head.bytesize < 2

      b0, b1 = head.unpack("CC")
      op = b0 & 15
      len = b1 & 127
      len = io.read(2).unpack1("n") if len == 126
      len = io.read(8).unpack1("Q>") if len == 127
      mask = io.read(4).bytes
      data = io.read(len).bytes.each_with_index.map { |b, i| b ^ mask[i % 4] }.pack("C*")
      case op
      when 8
        send.call(8, data[0, 2] || "")
        return
      when 1 then send.call(1, "echo:#{data.force_encoding(Encoding::UTF_8)}")
      end
    end
  end
end
