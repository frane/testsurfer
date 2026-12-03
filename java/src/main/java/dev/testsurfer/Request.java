package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.Collections;
import java.util.Locale;
import java.util.Map;

/** A request a page made (any kind: documents, scripts, images, fetch, XHR). */
public final class Request {
  final long id;
  private final String url;
  private final String method;
  final Map<String, String> headers;
  private final byte[] postData;
  private final String resourceType;
  private final boolean navigation;
  final boolean mainFrame;
  volatile Response response;
  volatile String failure;
  /** The hop before this one, when a redirect led here. */
  volatile Request redirectedFrom;
  volatile Request redirectedTo;
  final Wire wire;
  final String sessionId;

  Request(long id, String url, String method, Map<String, String> headers, byte[] postData, String resourceType, boolean navigation, boolean mainFrame, Wire wire, String sessionId) {
    this.id = id;
    this.url = url;
    this.method = method;
    this.headers = headers;
    this.postData = postData;
    this.resourceType = resourceType;
    this.navigation = navigation;
    this.mainFrame = mainFrame;
    this.wire = wire;
    this.sessionId = sessionId;
  }

  public String url() {
    return url;
  }

  public String method() {
    return method;
  }

  /** Headers with lowercase names; repeated ones joined by {@code , }. */
  public Map<String, String> headers() {
    return Collections.unmodifiableMap(headers);
  }

  public String headerValue(String name) {
    return headers.get(name.toLowerCase(Locale.ROOT));
  }

  /** The request body as text, or null. */
  public String postData() {
    return postData == null ? null : new String(postData, StandardCharsets.UTF_8);
  }

  public byte[] postDataBuffer() {
    return postData;
  }

  /** {@code document}, {@code script}, {@code stylesheet}, {@code image}, {@code font}, {@code media}, {@code fetch}, {@code websocket}, {@code manifest} or {@code other}. */
  public String resourceType() {
    return resourceType;
  }

  public boolean isNavigationRequest() {
    return navigation;
  }

  /** The response, once it arrived; null before. */
  public Response response() {
    return response;
  }

  /** Why the request failed ({@code net::ERR_...} or the route's abort reason), or null. */
  public String failure() {
    return failure;
  }

  /** The request whose redirect led to this one. */
  public Request redirectedFrom() {
    return redirectedFrom;
  }

  /** The request this one redirected to. */
  public Request redirectedTo() {
    return redirectedTo;
  }

  @Override
  public String toString() {
    return "Request(" + method + " " + url + ")";
  }
}
