package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.Locale;
import java.util.Map;

/** A response to an API request, body included. */
public final class APIResponse {
  private final int status;
  private final String statusText;
  private final String url;
  private final Map<String, String> headers;
  private final byte[] body;

  APIResponse(int status, String statusText, String url, Map<String, String> headers, byte[] body) {
    this.status = status;
    this.statusText = statusText;
    this.url = url;
    this.headers = headers;
    this.body = body;
  }

  public int status() {
    return status;
  }

  public String statusText() {
    return statusText;
  }

  /** 2xx. */
  public boolean ok() {
    return status >= 200 && status < 300;
  }

  /** The URL that answered, after redirects. */
  public String url() {
    return url;
  }

  public Map<String, String> headers() {
    return Collections.unmodifiableMap(headers);
  }

  public String headerValue(String name) {
    return headers.get(name.toLowerCase(Locale.ROOT));
  }

  public byte[] body() {
    return body.clone();
  }

  public String text() {
    return new String(body, StandardCharsets.UTF_8);
  }

  /** The body parsed as JSON. */
  public Object json() {
    try {
      return Json.parse(text());
    } catch (IllegalArgumentException e) {
      throw TestsurferException.usage("apiResponse.json: " + e.getMessage());
    }
  }

  /** Nothing to free: the body is already here. */
  public void dispose() {}

  @Override
  public String toString() {
    return "APIResponse(" + status + " " + url + ")";
  }
}
