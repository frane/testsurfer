package dev.testsurfer;

import dev.testsurfer.options.Cookie;
import java.io.IOException;
import java.net.URLEncoder;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Base64;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Locale;
import java.util.Map;
import java.util.concurrent.atomic.AtomicLong;

/**
 * Sends API requests (Playwright's {@code APIRequestContext}): HTTP from the
 * daemon ({@code vs_request}), which follows redirects and keeps cookies.
 * {@code page.request()} and {@code context.request()} share the context's jar
 * with its pages, both ways; {@code APIRequest.newContext} has a jar of its own.
 */
public final class APIRequestContext {
  private static final AtomicLong JAR_SEQ = new AtomicLong(1);

  private final Browser browser;
  /** The context's jar, through one of its pages; or null for a named jar. */
  private final BrowserContext context;
  private final String jarName;
  private final String baseUrl;
  private final Map<String, String> extraHeaders;
  /** {@code APIRequest.newContext} launched the browser for it. */
  private final boolean ownsBrowser;

  private APIRequestContext(Browser browser, BrowserContext context, String jarName, String baseUrl, Map<String, String> extraHeaders, boolean ownsBrowser) {
    this.browser = browser;
    this.context = context;
    this.jarName = jarName;
    this.baseUrl = baseUrl;
    this.extraHeaders = extraHeaders;
    this.ownsBrowser = ownsBrowser;
  }

  static APIRequestContext forContext(BrowserContext ctx) {
    return new APIRequestContext(ctx.browser, ctx, null, ctx.baseUrl, new LinkedHashMap<>(), false);
  }

  static APIRequestContext standalone(APIRequest.NewContextOptions o) {
    Browser browser = Browser.launch(new Browser.LaunchOptions().setBaseURL(o.baseURL));
    String name = "api-" + ProcessHandle.current().pid() + "-" + JAR_SEQ.getAndIncrement();
    APIRequestContext ctx = new APIRequestContext(browser, null, name, o.baseURL, new LinkedHashMap<>(o.extraHTTPHeaders), true);
    String state = o.storageState;
    if (state == null && o.storageStatePath != null) {
      try {
        state = Files.readString(o.storageStatePath);
      } catch (IOException e) {
        browser.close();
        throw TestsurferException.usage("storageState " + o.storageStatePath + ": " + e.getMessage());
      }
    }
    if (state != null) {
      List<Object> wire = new ArrayList<>();
      for (Cookie c : StorageState.parse(state).cookies) {
        Map<String, Object> m = new LinkedHashMap<>();
        m.put("name", c.name);
        m.put("value", c.value);
        m.put("domain", c.domain);
        m.put("path", c.path);
        m.put("expires_unix", c.expires != null && c.expires > 0 ? (long) c.expires.doubleValue() : null);
        m.put("secure", Boolean.TRUE.equals(c.secure));
        m.put("http_only", Boolean.TRUE.equals(c.httpOnly));
        m.put("same_site", c.sameSite == null ? "None" : BrowserContext.Cookies.sameSiteName(c.sameSite));
        wire.add(m);
      }
      browser.wire.call(
          new WireRequest("vs_request").arg("jar").arg(name).arg("set").arg(Base64.getEncoder().encodeToString(Json.stringify(wire).getBytes(StandardCharsets.UTF_8))));
    }
    return ctx;
  }

  private static String percent(String s) {
    return URLEncoder.encode(s, StandardCharsets.UTF_8).replace("*", "%2A").replace("%7E", "~");
  }

  /** Send a request; the method is the options' (GET by default). */
  public APIResponse fetch(String url, RequestOptions options) {
    RequestOptions o = options == null ? new RequestOptions() : options;
    String target = Page.resolveAgainst(baseUrl, url);
    List<List<String>> headers = new ArrayList<>();
    for (Map.Entry<String, String> e : extraHeaders.entrySet()) {
      headers.add(List.of(e.getKey(), e.getValue()));
    }
    byte[] body = o.data;
    if (o.hasJson) {
      headers.add(List.of("content-type", "application/json"));
      body = Json.stringify(o.json).getBytes(StandardCharsets.UTF_8);
    } else if (o.form != null && !o.form.fields.isEmpty()) {
      headers.add(List.of("content-type", "application/x-www-form-urlencoded"));
      List<String> parts = new ArrayList<>();
      for (Map.Entry<String, String> f : o.form.fields) {
        parts.add(percent(f.getKey()) + "=" + percent(f.getValue()));
      }
      body = String.join("&", parts).getBytes(StandardCharsets.UTF_8);
    }
    for (Map.Entry<String, String> e : o.headers.entrySet()) {
      headers.removeIf(h -> h.get(0).equalsIgnoreCase(e.getKey()));
      headers.add(List.of(e.getKey(), e.getValue()));
    }
    String method = (o.method == null ? "GET" : o.method).toUpperCase(Locale.ROOT);
    Map<String, Object> spec = Json.obj("method", method, "url", target, "headers", headers);
    if (body != null) {
      spec.put("body", Base64.getEncoder().encodeToString(body));
    }
    if (o.maxRedirects != null) {
      spec.put("maxRedirects", o.maxRedirects);
    }
    WireRequest req =
        new WireRequest("vs_request").arg("fetch").arg(Base64.getEncoder().encodeToString(Json.stringify(spec).getBytes(StandardCharsets.UTF_8)));
    if (context != null) {
      req.flag("session", context.sessionId).flag("page", context.jarPage());
    } else {
      req.flag("session", browser.sessionId).flag("jar", jarName);
    }
    Wire.Response resp = browser.wire.call(req);
    Route.Parsed block = Route.Parsed.of(resp.body);
    String b = resp.field("body ");
    return new APIResponse(block.status, block.statusText, block.url, block.headers, b == null ? new byte[0] : StreamEvent.unb64(b));
  }

  public APIResponse fetch(String url) {
    return fetch(url, new RequestOptions());
  }

  private APIResponse send(String method, String url, RequestOptions options) {
    RequestOptions o = options == null ? new RequestOptions() : options;
    o.method = method;
    return fetch(url, o);
  }

  public APIResponse get(String url) {
    return send("GET", url, null);
  }

  public APIResponse get(String url, RequestOptions options) {
    return send("GET", url, options);
  }

  public APIResponse head(String url) {
    return send("HEAD", url, null);
  }

  public APIResponse head(String url, RequestOptions options) {
    return send("HEAD", url, options);
  }

  public APIResponse post(String url) {
    return send("POST", url, null);
  }

  public APIResponse post(String url, RequestOptions options) {
    return send("POST", url, options);
  }

  public APIResponse put(String url, RequestOptions options) {
    return send("PUT", url, options);
  }

  public APIResponse patch(String url, RequestOptions options) {
    return send("PATCH", url, options);
  }

  public APIResponse delete(String url) {
    return send("DELETE", url, null);
  }

  public APIResponse delete(String url, RequestOptions options) {
    return send("DELETE", url, options);
  }

  /** The jar's cookies as storage state JSON (a request context has no storage of its own). */
  public String storageState() {
    StorageState s = new StorageState();
    if (context != null) {
      s.cookies.addAll(context.cookies());
    } else {
      Wire.Response resp = browser.wire.call(new WireRequest("vs_request").arg("jar").arg(jarName).arg("list"));
      s.cookies.addAll(BrowserContext.Cookies.fromJar(resp.body.isEmpty() ? "[]" : resp.body.get(0)));
    }
    return s.toJson();
  }

  /** The jar's cookies. */
  public List<Cookie> cookies() {
    return StorageState.parse(storageState()).cookies;
  }

  /** Drop the jar (and the browser {@code APIRequest.newContext} launched). */
  public void dispose() {
    if (jarName != null) {
      try {
        browser.wire.call(new WireRequest("vs_request").arg("jar").arg(jarName).arg("drop"));
      } catch (RuntimeException ignored) {
        // Already gone.
      }
    }
    if (ownsBrowser) {
      browser.close();
    }
  }
}
