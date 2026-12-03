package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.Locale;
import java.util.Map;

/** A response to a request. */
public final class Response {
  final long id;
  private final String url;
  private final int status;
  private final String statusText;
  final Map<String, String> headers;
  private final boolean fromServiceWorker;
  private final Request request;
  /** Set for a response already in hand ({@code route.fetch}, a service worker's). */
  final byte[] body;

  Response(long id, String url, int status, String statusText, Map<String, String> headers, boolean fromServiceWorker, Request request, byte[] body) {
    this.id = id;
    this.url = url;
    this.status = status;
    this.statusText = statusText;
    this.headers = headers;
    this.fromServiceWorker = fromServiceWorker;
    this.request = request;
    this.body = body;
  }

  public String url() {
    return url;
  }

  public int status() {
    return status;
  }

  public String statusText() {
    return statusText;
  }

  /** Status in the 2xx range. */
  public boolean ok() {
    return status >= 200 && status < 300;
  }

  public Map<String, String> headers() {
    return Collections.unmodifiableMap(headers);
  }

  public String headerValue(String name) {
    return headers.get(name.toLowerCase(Locale.ROOT));
  }

  /** A service worker built or took the response. */
  public boolean fromServiceWorker() {
    return fromServiceWorker;
  }

  public Request request() {
    return request;
  }

  /** The body, as the proxy delivered it. */
  public byte[] body() {
    if (body != null) {
      return body.clone();
    }
    Wire.Response r = request.wire.call(new WireRequest("vs_net_body").arg(id).flag("session", request.sessionId));
    String line = r.field("body ");
    return line == null ? new byte[0] : StreamEvent.unb64(line);
  }

  public String text() {
    return new String(body(), StandardCharsets.UTF_8);
  }

  /** The body parsed as JSON (maps, lists, strings, numbers, booleans). */
  public Object json() {
    try {
      return Json.parse(text());
    } catch (IllegalArgumentException e) {
      throw TestsurferException.usage("response.json: " + e.getMessage());
    }
  }

  @Override
  public String toString() {
    return "Response(" + status + " " + url + ")";
  }
}
