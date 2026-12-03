package dev.testsurfer;

import dev.testsurfer.options.FormData;
import java.nio.charset.StandardCharsets;
import java.util.LinkedHashMap;
import java.util.Map;

/** What an API request carries besides its URL. */
public class RequestOptions {
  String method;
  final Map<String, String> headers = new LinkedHashMap<>();
  byte[] data;
  Object json;
  boolean hasJson;
  FormData form;
  Integer maxRedirects;

  public static RequestOptions create() {
    return new RequestOptions();
  }

  /** GET, POST, ... (for {@code fetch}). */
  public RequestOptions setMethod(String method) {
    this.method = method;
    return this;
  }

  public RequestOptions setHeader(String name, String value) {
    headers.put(name, value);
    return this;
  }

  /** A raw body. */
  public RequestOptions setData(String data) {
    this.data = data.getBytes(StandardCharsets.UTF_8);
    return this;
  }

  public RequestOptions setData(byte[] data) {
    this.data = data;
    return this;
  }

  /** A JSON body (sets {@code Content-Type: application/json}): maps, lists, strings, numbers, booleans. */
  public RequestOptions setData(Object data) {
    if (data instanceof String) {
      return setData((String) data);
    }
    if (data instanceof byte[]) {
      return setData((byte[]) data);
    }
    this.json = data;
    this.hasJson = true;
    return this;
  }

  /** Form fields, URL-encoded (sets {@code Content-Type}). */
  public RequestOptions setForm(FormData form) {
    this.form = form;
    return this;
  }

  /** Redirects to follow (default 20; 0 returns the first response). */
  public RequestOptions setMaxRedirects(int maxRedirects) {
    this.maxRedirects = maxRedirects;
    return this;
  }
}
