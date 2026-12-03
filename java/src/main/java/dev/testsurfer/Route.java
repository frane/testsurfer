package dev.testsurfer;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.TreeMap;

/** A held request a route handler decides: fulfill, resume, abort, or fall back. */
public final class Route {
  /** How a held request was settled. */
  enum Settled {
    PENDING,
    DECIDED,
    /** The handler fell back: the next handler, or the network, decides. */
    FELL_BACK
  }

  /** Changes {@code resume} and {@code fallback} make to a request. */
  static final class Overrides {
    String url;
    String method;
    Map<String, String> headers;
    byte[] postData;

    Overrides copy() {
      Overrides o = new Overrides();
      o.url = url;
      o.method = method;
      o.headers = headers;
      o.postData = postData;
      return o;
    }
  }

  /** Options of {@link #resume(ResumeOptions)}. */
  public static class ResumeOptions {
    public String url;
    public String method;
    public Map<String, String> headers;
    public byte[] postData;

    public ResumeOptions setUrl(String url) {
      this.url = url;
      return this;
    }

    public ResumeOptions setMethod(String method) {
      this.method = method;
      return this;
    }

    /** Replaces every header of the request. */
    public ResumeOptions setHeaders(Map<String, String> headers) {
      this.headers = headers;
      return this;
    }

    public ResumeOptions setPostData(String postData) {
      this.postData = postData.getBytes(StandardCharsets.UTF_8);
      return this;
    }

    public ResumeOptions setPostData(byte[] postData) {
      this.postData = postData;
      return this;
    }

    Overrides overrides() {
      Overrides o = new Overrides();
      o.url = url;
      o.method = method;
      o.headers = headers == null ? null : lower(headers);
      o.postData = postData;
      return o;
    }
  }

  /** Options of {@link #fallback(FallbackOptions)}: carried to the next handler. */
  public static class FallbackOptions extends ResumeOptions {}

  /** Options of {@link #fetch(FetchOptions)}. */
  public static class FetchOptions extends ResumeOptions {}

  /** A response a route answers with. */
  public static class FulfillOptions {
    public Integer status;
    public Map<String, String> headers;
    public String contentType;
    public byte[] body;
    public Response response;

    /** Default 200, or the {@link #setResponse response}'s. */
    public FulfillOptions setStatus(int status) {
      this.status = status;
      return this;
    }

    public FulfillOptions setHeaders(Map<String, String> headers) {
      this.headers = headers;
      return this;
    }

    public FulfillOptions setContentType(String contentType) {
      this.contentType = contentType;
      return this;
    }

    public FulfillOptions setBody(String body) {
      this.body = body.getBytes(StandardCharsets.UTF_8);
      return this;
    }

    public FulfillOptions setBodyBytes(byte[] body) {
      this.body = body;
      return this;
    }

    /** The body as JSON, with {@code Content-Type: application/json}. */
    public FulfillOptions setJson(Object value) {
      this.body = Json.stringify(value).getBytes(StandardCharsets.UTF_8);
      this.contentType = "application/json";
      return this;
    }

    /** The body from a file. */
    public FulfillOptions setPath(Path path) {
      try {
        this.body = Files.readAllBytes(path);
      } catch (IOException e) {
        throw TestsurferException.usage("route.fulfill: " + path + ": " + e.getMessage());
      }
      return this;
    }

    /** Start from {@code response} (from {@link Route#fetch()}): its status, headers and body unless set here. */
    public FulfillOptions setResponse(Response response) {
      this.response = response;
      return this;
    }
  }

  private final Request request;
  private Settled state = Settled.PENDING;
  /** What {@code fallback} added for later handlers. */
  private Overrides fallthrough;

  Route(Request request, Overrides fallthrough) {
    this.request = request;
    this.fallthrough = fallthrough;
  }

  public Request request() {
    return request;
  }

  synchronized Settled settled() {
    return state;
  }

  synchronized Overrides fallthrough() {
    return fallthrough.copy();
  }

  private synchronized void take() {
    if (state != Settled.PENDING) {
      throw TestsurferException.usage("Route is already handled!");
    }
    state = Settled.DECIDED;
  }

  private WireRequest call(String primitive) {
    return new WireRequest(primitive).arg(request.id).flag("session", request.sessionId);
  }

  static Map<String, String> lower(Map<String, String> h) {
    Map<String, String> out = new TreeMap<>();
    for (Map.Entry<String, String> e : h.entrySet()) {
      out.put(e.getKey().toLowerCase(Locale.ROOT), e.getValue());
    }
    return out;
  }

  static String headerLines(Map<String, String> h) {
    List<String> lines = new ArrayList<>();
    for (Map.Entry<String, String> e : h.entrySet()) {
      lines.add(e.getKey() + ": " + e.getValue());
    }
    return String.join("\n", lines);
  }

  private static WireRequest withOverrides(WireRequest req, Overrides o) {
    if (o.url != null) {
      req.flag("url", o.url);
    }
    if (o.method != null) {
      req.flag("method", o.method);
    }
    if (o.headers != null) {
      req.flag("headers", headerLines(o.headers));
    }
    if (o.postData != null) {
      req.flag("body-b64", Base64.getEncoder().encodeToString(o.postData));
    }
    return req;
  }

  private synchronized Overrides merged(Overrides o) {
    Overrides base = fallthrough;
    Overrides m = new Overrides();
    m.url = o.url != null ? o.url : base.url;
    m.method = o.method != null ? o.method : base.method;
    m.headers = o.headers != null ? o.headers : base.headers;
    m.postData = o.postData != null ? o.postData : base.postData;
    return m;
  }

  /** Answer with a 200 and no body. */
  public void fulfill() {
    fulfill(new FulfillOptions());
  }

  /** Answer with {@code options}; the request never reaches the network. */
  public void fulfill(FulfillOptions options) {
    take();
    Map<String, String> headers = new TreeMap<>();
    int status = 200;
    byte[] body = options.body;
    if (options.response != null) {
      status = options.response.status();
      headers.putAll(options.response.headers);
      // The body may change; the daemon sets its length.
      headers.remove("content-length");
      headers.remove("content-encoding");
      headers.remove("transfer-encoding");
      if (body == null) {
        body = options.response.body == null ? new byte[0] : options.response.body;
      }
    }
    if (options.headers != null) {
      if (options.response != null) {
        headers.clear();
      }
      headers.putAll(lower(options.headers));
    }
    if (options.status != null) {
      status = options.status;
    }
    if (options.contentType != null) {
      headers.put("content-type", options.contentType);
    }
    WireRequest req = call("vs_net_fulfill").flag("status", status);
    if (!headers.isEmpty()) {
      req.flag("headers", headerLines(headers));
    }
    if (body != null && body.length > 0) {
      req.flag("body-b64", Base64.getEncoder().encodeToString(body));
    }
    request.wire.call(req);
  }

  /** Send the request on unchanged (Playwright's {@code route.continue}). */
  public void resume() {
    resume(new ResumeOptions());
  }

  /** Send the request on with {@code options} applied. */
  public void resume(ResumeOptions options) {
    take();
    Overrides o = merged(options.overrides());
    request.wire.call(withOverrides(call("vs_net_continue"), o));
  }

  /** Fail the request with {@code failed}. */
  public void abort() {
    abort(null);
  }

  /** Fail the request ({@code failed} by default, or e.g. {@code connectionrefused}). */
  public void abort(String errorCode) {
    take();
    String code = errorCode == null ? "failed" : errorCode;
    request.failure = code;
    request.wire.call(call("vs_net_abort").flag("error", code));
  }

  /** Let the next matching handler decide, or the network. */
  public void fallback() {
    fallback(new FallbackOptions());
  }

  /** Let the next matching handler decide, or the network; {@code options} carry over. */
  public void fallback(FallbackOptions options) {
    Overrides m = merged(options.overrides());
    synchronized (this) {
      if (state != Settled.PENDING) {
        throw TestsurferException.usage("Route is already handled!");
      }
      state = Settled.FELL_BACK;
      fallthrough = m;
    }
  }

  /** Perform the request and return its response, without delivering it. */
  public Response fetch() {
    return fetch(new FetchOptions());
  }

  /**
   * Perform the request (with {@code options}) and return its response,
   * without delivering it: the handler then fulfills with it, or changes it.
   */
  public Response fetch(FetchOptions options) {
    Overrides o = merged(options.overrides());
    Wire.Response resp = request.wire.call(withOverrides(call("vs_net_fetch"), o));
    Parsed p = Parsed.of(resp.body);
    String b = resp.field("body ");
    return new Response(request.id, p.url, p.status, p.statusText, p.headers, false, request, b == null ? new byte[0] : StreamEvent.unb64(b));
  }

  /** A response block: {@code res <id> <status> <url> <reason>} and {@code h} lines. */
  static final class Parsed {
    long id;
    int status;
    String url = "";
    String statusText = "";
    final Map<String, String> headers = new TreeMap<>();

    static Parsed of(List<String> lines) {
      Parsed out = new Parsed();
      for (String line : lines) {
        if (line.startsWith("res ")) {
          String[] parts = line.substring(4).split(" ", 4);
          try {
            out.id = Long.parseLong(parts[0]);
          } catch (NumberFormatException e) {
            out.id = 0;
          }
          try {
            out.status = parts.length > 1 ? Integer.parseInt(parts[1]) : 0;
          } catch (NumberFormatException e) {
            out.status = 0;
          }
          out.url = parts.length > 2 ? parts[2] : "";
          out.statusText = parts.length > 3 ? parts[3] : "";
        } else if (line.startsWith("h ")) {
          StreamEvent.addHeader(out.headers, line.substring(2));
        }
      }
      return out;
    }
  }
}
