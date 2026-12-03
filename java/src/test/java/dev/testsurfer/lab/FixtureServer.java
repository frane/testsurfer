package dev.testsurfer.lab;

import com.sun.net.httpserver.HttpExchange;
import com.sun.net.httpserver.HttpServer;
import dev.testsurfer.Json;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.ServerSocket;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.security.MessageDigest;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.Executors;

/**
 * The lab's fixture server (lab/server.mjs), in Java so the test JVM owns it:
 * static files from lab/fixtures, the dynamic routes the network cases need,
 * and a WebSocket echo on a port of its own. It listens on 127.0.0.1;
 * {@code localhost} on the same port is a second origin of it.
 */
public final class FixtureServer {
  private static String origin;
  private static String wsOrigin;

  private FixtureServer() {}

  /** The server's origin, e.g. {@code http://127.0.0.1:53211}, started once per JVM. */
  public static synchronized String origin() {
    if (origin == null) {
      start();
    }
    return origin;
  }

  /** The WebSocket echo's origin, e.g. {@code ws://127.0.0.1:53212}. */
  public static synchronized String wsOrigin() {
    if (wsOrigin == null) {
      start();
    }
    return wsOrigin;
  }

  static Path root() {
    String r = System.getProperty("lab.fixtures");
    return r != null ? Path.of(r) : Path.of(System.getProperty("user.dir")).resolve("../lab/fixtures").normalize();
  }

  private static void start() {
    try {
      InetAddress lo = InetAddress.getByName("127.0.0.1");
      HttpServer http = HttpServer.create(new InetSocketAddress(lo, 0), 64);
      http.setExecutor(Executors.newCachedThreadPool(daemon("fixture-http")));
      http.createContext("/", FixtureServer::serve);
      http.start();
      origin = "http://127.0.0.1:" + http.getAddress().getPort();
      ServerSocket ws = new ServerSocket(0, 64, lo);
      wsOrigin = "ws://127.0.0.1:" + ws.getLocalPort();
      Thread t = new Thread(() -> acceptLoop(ws), "fixture-ws");
      t.setDaemon(true);
      t.start();
    } catch (IOException e) {
      throw new IllegalStateException("cannot start the fixture server", e);
    }
  }

  private static java.util.concurrent.ThreadFactory daemon(String name) {
    return r -> {
      Thread t = new Thread(r, name);
      t.setDaemon(true);
      return t;
    };
  }

  private static void respond(HttpExchange ex, int status, Map<String, String> headers, byte[] body) throws IOException {
    for (Map.Entry<String, String> h : headers.entrySet()) {
      ex.getResponseHeaders().add(h.getKey(), h.getValue());
    }
    ex.sendResponseHeaders(status, body.length == 0 ? -1 : body.length);
    if (body.length > 0) {
      try (OutputStream out = ex.getResponseBody()) {
        out.write(body);
      }
    }
    ex.close();
  }

  private static void json(HttpExchange ex, Object v) throws IOException {
    respond(ex, 200, Map.of("content-type", "application/json", "access-control-allow-origin", "*"), Json.stringify(v).getBytes(StandardCharsets.UTF_8));
  }

  private static String contentType(Path p) {
    String n = p.getFileName().toString();
    String ext = n.contains(".") ? n.substring(n.lastIndexOf('.') + 1) : "";
    switch (ext) {
      case "html":
        return "text/html; charset=utf-8";
      case "js":
        return "text/javascript";
      case "css":
        return "text/css";
      case "json":
        return "application/json";
      case "png":
        return "image/png";
      case "svg":
        return "image/svg+xml";
      case "txt":
        return "text/plain";
      default:
        return "application/octet-stream";
    }
  }

  private static void serve(HttpExchange ex) throws IOException {
    try (InputStream in = ex.getRequestBody()) {
      in.readAllBytes();
    }
    String path = ex.getRequestURI().getRawPath();
    switch (path) {
      case "/api/items":
        json(ex, Map.of("items", List.of("alpha", "bravo", "charlie")));
        return;
      case "/api/echo-headers":
        {
          Map<String, Object> m = new LinkedHashMap<>();
          for (Map.Entry<String, List<String>> e : ex.getRequestHeaders().entrySet()) {
            List<String> vs = e.getValue();
            m.put(e.getKey().toLowerCase(Locale.ROOT), vs.isEmpty() ? "" : vs.get(vs.size() - 1));
          }
          json(ex, m);
          return;
        }
      case "/api/slow":
        try {
          Thread.sleep(800);
        } catch (InterruptedException e) {
          Thread.currentThread().interrupt();
        }
        json(ex, Map.of("slow", true));
        return;
      case "/redirect":
        respond(ex, 302, Map.of("location", "/redirect-2"), new byte[0]);
        return;
      case "/redirect-2":
        respond(ex, 301, Map.of("location", "/network/landed.html"), new byte[0]);
        return;
      case "/set-cookie":
        respond(ex, 200, Map.of("set-cookie", "lab=1; Path=/", "content-type", "text/plain"), "ok".getBytes(StandardCharsets.UTF_8));
        return;
      case "/cookies":
        {
          String c = ex.getRequestHeaders().getFirst("cookie");
          json(ex, Map.of("cookie", c == null ? "" : c));
          return;
        }
      case "/download-file":
        respond(
            ex,
            200,
            Map.of("content-type", "text/plain", "content-disposition", "attachment; filename=\"report.txt\""),
            "lab report".getBytes(StandardCharsets.UTF_8));
        return;
      case "/basic-auth":
        {
          String want = "Basic " + Base64.getEncoder().encodeToString("lab:secret".getBytes(StandardCharsets.UTF_8));
          if (!want.equals(ex.getRequestHeaders().getFirst("authorization"))) {
            respond(ex, 401, Map.of("www-authenticate", "Basic realm=\"lab\"", "content-type", "text/plain"), "no".getBytes(StandardCharsets.UTF_8));
            return;
          }
          respond(ex, 200, Map.of("content-type", "text/html"), "<!doctype html><title>auth</title><p id=\"who\">signed in</p>".getBytes(StandardCharsets.UTF_8));
          return;
        }
      default:
        break;
    }
    String rel = path.replaceFirst("^/+", "");
    for (String part : rel.split("/")) {
      if (part.equals("..")) {
        respond(ex, 403, Map.of(), new byte[0]);
        return;
      }
    }
    Path file = root().resolve(rel);
    if (Files.isDirectory(file)) {
      file = file.resolve("index.html");
    }
    if (Files.isRegularFile(file)) {
      respond(ex, 200, Map.of("content-type", contentType(file)), Files.readAllBytes(file));
    } else {
      respond(ex, 404, Map.of("content-type", "text/plain"), "not found".getBytes(StandardCharsets.UTF_8));
    }
  }

  // --- WebSocket echo -------------------------------------------------------

  private static void acceptLoop(ServerSocket server) {
    while (true) {
      try {
        Socket s = server.accept();
        Thread t = new Thread(() -> websocket(s), "fixture-ws-conn");
        t.setDaemon(true);
        t.start();
      } catch (IOException e) {
        return;
      }
    }
  }

  private static String readLine(InputStream in) throws IOException {
    StringBuilder b = new StringBuilder();
    int c;
    while ((c = in.read()) >= 0) {
      if (c == '\n') {
        break;
      }
      if (c != '\r') {
        b.append((char) c);
      }
    }
    return c < 0 && b.length() == 0 ? null : b.toString();
  }

  /** A minimal WebSocket echo (RFC 6455): text frames come back as {@code echo:<text>}. */
  private static void websocket(Socket s) {
    try (s) {
      InputStream in = s.getInputStream();
      OutputStream out = s.getOutputStream();
      String line = readLine(in);
      if (line == null) {
        return;
      }
      String key = "";
      while ((line = readLine(in)) != null && !line.isEmpty()) {
        int colon = line.indexOf(':');
        if (colon > 0 && line.substring(0, colon).trim().equalsIgnoreCase("sec-websocket-key")) {
          key = line.substring(colon + 1).trim();
        }
      }
      byte[] sha = MessageDigest.getInstance("SHA-1").digest((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").getBytes(StandardCharsets.US_ASCII));
      String accept = Base64.getEncoder().encodeToString(sha);
      out.write(
          ("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n")
              .getBytes(StandardCharsets.US_ASCII));
      out.flush();
      while (true) {
        byte[] head = in.readNBytes(2);
        if (head.length < 2) {
          return;
        }
        int op = head[0] & 15;
        int len = head[1] & 127;
        if (len == 126) {
          byte[] ext = in.readNBytes(2);
          len = ((ext[0] & 0xff) << 8) | (ext[1] & 0xff);
        }
        byte[] mask = in.readNBytes(4);
        byte[] data = in.readNBytes(len);
        for (int i = 0; i < data.length; i++) {
          data[i] ^= mask[i % 4];
        }
        if (op == 8) {
          send(out, 8, java.util.Arrays.copyOf(data, Math.min(2, data.length)));
          return;
        }
        if (op == 1) {
          send(out, 1, ("echo:" + new String(data, StandardCharsets.UTF_8)).getBytes(StandardCharsets.UTF_8));
        }
      }
    } catch (IOException | java.security.NoSuchAlgorithmException e) {
      // The client went away.
    }
  }

  private static void send(OutputStream out, int op, byte[] data) throws IOException {
    java.io.ByteArrayOutputStream f = new java.io.ByteArrayOutputStream();
    f.write(0x80 | op);
    if (data.length < 126) {
      f.write(data.length);
    } else {
      f.write(126);
      f.write((data.length >> 8) & 0xff);
      f.write(data.length & 0xff);
    }
    f.write(data);
    out.write(f.toByteArray());
    out.flush();
  }
}
