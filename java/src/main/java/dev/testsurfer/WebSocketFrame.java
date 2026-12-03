package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.Arrays;
import java.util.Base64;

/** A WebSocket message: text, or binary. */
public final class WebSocketFrame {
  private final String text;
  private final byte[] binary;

  private WebSocketFrame(String text, byte[] binary) {
    this.text = text;
    this.binary = binary;
  }

  public static WebSocketFrame text(String s) {
    return new WebSocketFrame(s, null);
  }

  public static WebSocketFrame binary(byte[] b) {
    return new WebSocketFrame(null, b);
  }

  static WebSocketFrame fromWire(Object d) {
    if (d == null) {
      return text("");
    }
    String b = Json.getString(d, "b");
    if (b != null) {
      return binary(StreamEvent.unb64(b));
    }
    String s = Json.getString(d, "s");
    return text(s == null ? "" : s);
  }

  Object wire() {
    return binary != null ? Json.obj("b", Base64.getEncoder().encodeToString(binary)) : Json.obj("s", text);
  }

  /** The text of a text message (a binary one decoded as UTF-8). */
  public String text() {
    return binary != null ? new String(binary, StandardCharsets.UTF_8) : text;
  }

  /** The bytes of a binary message, or null for a text one. */
  public byte[] binary() {
    return binary;
  }

  public boolean isBinary() {
    return binary != null;
  }

  @Override
  public boolean equals(Object o) {
    if (!(o instanceof WebSocketFrame)) {
      return false;
    }
    WebSocketFrame f = (WebSocketFrame) o;
    return java.util.Objects.equals(text, f.text) && Arrays.equals(binary, f.binary);
  }

  @Override
  public int hashCode() {
    return java.util.Objects.hash(text, Arrays.hashCode(binary));
  }

  @Override
  public String toString() {
    return binary != null ? "WebSocketFrame(" + binary.length + " bytes)" : "WebSocketFrame(" + Json.quote(text) + ")";
  }
}
