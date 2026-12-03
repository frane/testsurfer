using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Testsurfer.Lab.Support;

/// <summary>
/// The lab's fixture server (lab/server.mjs), in C# so the test run owns it:
/// static files from lab/fixtures, the dynamic routes the network cases need,
/// and a WebSocket echo. It listens on 127.0.0.1; <c>localhost</c> on the same
/// port is a second origin of it.
/// </summary>
public static class FixtureServer
{
    static readonly Lazy<string> OriginValue = new(Start, LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>The server's origin, e.g. <c>http://127.0.0.1:53211</c>, started once per test run.</summary>
    public static string Origin => OriginValue.Value;

    static string Start()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var thread = new Thread(() =>
        {
            while (true)
            {
                TcpClient client;
                try
                {
                    client = listener.AcceptTcpClient();
                }
                catch (SocketException)
                {
                    return;
                }
                _ = Task.Run(() =>
                {
                    try
                    {
                        Serve(client);
                    }
                    catch (Exception)
                    {
                    }
                    finally
                    {
                        client.Dispose();
                    }
                });
            }
        })
        { IsBackground = true, Name = "lab fixture server" };
        thread.Start();
        return $"http://127.0.0.1:{port}";
    }

    /// <summary>lab/fixtures: the first ancestor of the test binary that holds it.</summary>
    static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var candidate = Path.Combine(dir.FullName, "lab", "fixtures");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new InvalidOperationException("lab/fixtures not found above " + AppContext.BaseDirectory);
    }

    static readonly Lazy<string> RootDir = new(Root);

    sealed class Req
    {
        public string Method = "";
        public string Path = "/";
        public List<(string Key, string Value)> Headers = new();

        public string? Header(string name) => Headers.FirstOrDefault(h => string.Equals(h.Key, name, StringComparison.OrdinalIgnoreCase)).Value;
    }

    static string? ReadLine(Stream s)
    {
        var bytes = new List<byte>();
        while (true)
        {
            var b = s.ReadByte();
            if (b < 0)
            {
                return bytes.Count == 0 ? null : Encoding.UTF8.GetString(bytes.ToArray());
            }
            if (b == '\n')
            {
                return Encoding.UTF8.GetString(bytes.ToArray()).TrimEnd('\r');
            }
            bytes.Add((byte)b);
        }
    }

    static Req? ReadRequest(Stream s)
    {
        var line = ReadLine(s);
        if (line == null)
        {
            return null;
        }
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var req = new Req { Method = parts.ElementAtOrDefault(0) ?? "", Path = parts.ElementAtOrDefault(1) ?? "/" };
        var length = 0;
        while (true)
        {
            var h = ReadLine(s);
            if (string.IsNullOrWhiteSpace(h))
            {
                break;
            }
            var colon = h.IndexOf(':');
            if (colon < 0)
            {
                continue;
            }
            var k = h.Substring(0, colon).Trim().ToLowerInvariant();
            var v = h.Substring(colon + 1).Trim();
            if (k == "content-length")
            {
                int.TryParse(v, out length);
            }
            req.Headers.Add((k, v));
        }
        var body = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = s.Read(body, read, length - read);
            if (n <= 0)
            {
                break;
            }
            read += n;
        }
        return req;
    }

    static void Respond(Stream s, string status, IEnumerable<(string, string)> headers, byte[] body)
    {
        var head = new StringBuilder($"HTTP/1.1 {status}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n");
        foreach (var (k, v) in headers)
        {
            head.Append($"{k}: {v}\r\n");
        }
        head.Append("\r\n");
        s.Write(Encoding.UTF8.GetBytes(head.ToString()));
        s.Write(body);
        s.Flush();
    }

    static void Json(Stream s, JsonNode v) =>
        Respond(s, "200 OK", new[] { ("content-type", "application/json"), ("access-control-allow-origin", "*") }, Encoding.UTF8.GetBytes(v.ToJsonString()));

    static string ContentType(string path) => Path.GetExtension(path).TrimStart('.') switch
    {
        "html" => "text/html; charset=utf-8",
        "js" => "text/javascript",
        "css" => "text/css",
        "json" => "application/json",
        "png" => "image/png",
        "svg" => "image/svg+xml",
        "txt" => "text/plain",
        _ => "application/octet-stream",
    };

    static void Serve(TcpClient client)
    {
        var s = client.GetStream();
        var req = ReadRequest(s);
        if (req == null)
        {
            return;
        }
        if (string.Equals(req.Header("upgrade"), "websocket", StringComparison.OrdinalIgnoreCase))
        {
            WebSocketEcho(s, req);
            return;
        }
        var path = req.Path.Split('?', '#')[0];
        switch (path)
        {
            case "/api/items":
                Json(s, new JsonObject { ["items"] = new JsonArray("alpha", "bravo", "charlie") });
                return;
            case "/api/echo-headers":
            {
                var o = new JsonObject();
                foreach (var (k, v) in req.Headers)
                {
                    o[k] = v;
                }
                Json(s, o);
                return;
            }
            case "/api/slow":
                Thread.Sleep(800);
                Json(s, new JsonObject { ["slow"] = true });
                return;
            case "/redirect":
                Respond(s, "302 Found", new[] { ("location", "/redirect-2") }, Array.Empty<byte>());
                return;
            case "/redirect-2":
                Respond(s, "301 Moved Permanently", new[] { ("location", "/network/landed.html") }, Array.Empty<byte>());
                return;
            case "/set-cookie":
                Respond(s, "200 OK", new[] { ("set-cookie", "lab=1; Path=/"), ("content-type", "text/plain") }, Encoding.UTF8.GetBytes("ok"));
                return;
            case "/cookies":
                Json(s, new JsonObject { ["cookie"] = req.Header("cookie") ?? "" });
                return;
            case "/download-file":
                Respond(s, "200 OK", new[] { ("content-type", "text/plain"), ("content-disposition", "attachment; filename=\"report.txt\"") },
                    Encoding.UTF8.GetBytes("lab report"));
                return;
            case "/basic-auth":
            {
                var want = "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes("lab:secret"));
                if (req.Header("authorization") != want)
                {
                    Respond(s, "401 Unauthorized", new[] { ("www-authenticate", "Basic realm=\"lab\""), ("content-type", "text/plain") }, Encoding.UTF8.GetBytes("no"));
                    return;
                }
                Respond(s, "200 OK", new[] { ("content-type", "text/html") }, Encoding.UTF8.GetBytes("<!doctype html><title>auth</title><p id=\"who\">signed in</p>"));
                return;
            }
        }
        var rel = path.TrimStart('/');
        if (rel.Split('/').Contains(".."))
        {
            Respond(s, "403 Forbidden", Array.Empty<(string, string)>(), Array.Empty<byte>());
            return;
        }
        var file = Path.Combine(RootDir.Value, Uri.UnescapeDataString(rel));
        if (Directory.Exists(file))
        {
            file = Path.Combine(file, "index.html");
        }
        if (File.Exists(file))
        {
            Respond(s, "200 OK", new[] { ("content-type", ContentType(file)) }, File.ReadAllBytes(file));
        }
        else
        {
            Respond(s, "404 Not Found", new[] { ("content-type", "text/plain") }, Encoding.UTF8.GetBytes("not found"));
        }
    }

    static void ReadExact(Stream s, byte[] buf)
    {
        var read = 0;
        while (read < buf.Length)
        {
            var n = s.Read(buf, read, buf.Length - read);
            if (n <= 0)
            {
                throw new EndOfStreamException();
            }
            read += n;
        }
    }

    /// <summary>A minimal WebSocket echo server (RFC 6455): text frames come back as <c>echo:&lt;text&gt;</c>.</summary>
    static void WebSocketEcho(Stream s, Req req)
    {
        var key = req.Header("sec-websocket-key") ?? "";
        var accept = Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        s.Write(Encoding.UTF8.GetBytes($"HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"));
        void Send(byte op, byte[] data)
        {
            var frame = new List<byte> { (byte)(0x80 | op) };
            if (data.Length < 126)
            {
                frame.Add((byte)data.Length);
            }
            else
            {
                frame.Add(126);
                frame.Add((byte)(data.Length >> 8));
                frame.Add((byte)data.Length);
            }
            frame.AddRange(data);
            s.Write(frame.ToArray());
        }
        while (true)
        {
            var head = new byte[2];
            ReadExact(s, head);
            var op = (byte)(head[0] & 15);
            var len = head[1] & 127;
            if (len == 126)
            {
                var ext = new byte[2];
                ReadExact(s, ext);
                len = ext[0] << 8 | ext[1];
            }
            var mask = new byte[4];
            ReadExact(s, mask);
            var data = new byte[len];
            ReadExact(s, data);
            for (var i = 0; i < data.Length; i++)
            {
                data[i] ^= mask[i % 4];
            }
            switch (op)
            {
                case 8:
                    Send(8, data.Take(2).ToArray());
                    return;
                case 1:
                    Send(1, Encoding.UTF8.GetBytes("echo:" + Encoding.UTF8.GetString(data)));
                    break;
            }
        }
    }
}
