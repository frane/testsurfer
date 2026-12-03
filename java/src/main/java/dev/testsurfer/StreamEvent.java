package dev.testsurfer;

import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

/** One event of the session stream, parsed (vibesurfer PRIMITIVES.md 19b). */
final class StreamEvent {
  enum Type {
    REQ,
    RES,
    FIN,
    FAIL,
    PAGE,
    CLOSE,
    CRASH,
    DIALOG,
    EV,
    SW,
    DOWNLOAD
  }

  final Type type;
  long id;
  String method;
  String url;
  /** Resource type of a request. */
  String kind;
  boolean nav;
  boolean mainFrame;
  final Map<String, String> headers = new TreeMap<>();
  byte[] body;
  int status;
  String reason;
  String error;
  String opener;
  String page;
  String message;
  String defaultValue;
  /** Page events (EV), as JSON. */
  List<Object> events;
  /** A response a service worker built (SW). */
  Object info;
  String filename;
  long size;
  String mime;

  StreamEvent(Type type) {
    this.type = type;
  }

  static byte[] unb64(String s) {
    try {
      return Base64.getDecoder().decode(s.trim());
    } catch (IllegalArgumentException e) {
      return new byte[0];
    }
  }

  static String unb64Text(String s) {
    return new String(unb64(s), StandardCharsets.UTF_8);
  }

  /** Add a {@code Name: value} header line; repeated names join with {@code , }. */
  static void addHeader(Map<String, String> headers, String line) {
    int i = line.indexOf(": ");
    String k = (i < 0 ? line : line.substring(0, i)).toLowerCase(java.util.Locale.ROOT);
    String v = i < 0 ? "" : line.substring(i + 2);
    headers.merge(k, v, (a, b) -> a + ", " + b);
  }

  private static String field(String[] parts, String key) {
    for (String p : parts) {
      if (p.startsWith(key + "=")) {
        return p.substring(key.length() + 1);
      }
    }
    return null;
  }

  private static long num(String[] parts, int i) {
    try {
      return i < parts.length ? Long.parseLong(parts[i]) : 0;
    } catch (NumberFormatException e) {
      return 0;
    }
  }

  private static String text(String[] parts, int i) {
    return i < parts.length ? parts[i] : "";
  }

  private static String joinFrom(String[] parts, int i) {
    if (i >= parts.length) {
      return "";
    }
    return String.join(" ", java.util.Arrays.copyOfRange(parts, i, parts.length));
  }

  /** Split a {@code vs_net_poll} body into events. */
  static List<StreamEvent> parse(List<String> lines) {
    List<StreamEvent> out = new ArrayList<>();
    for (String line : lines) {
      StreamEvent last = out.isEmpty() ? null : out.get(out.size() - 1);
      if (line.startsWith("h ")) {
        if (last != null && (last.type == Type.REQ || last.type == Type.RES)) {
          addHeader(last.headers, line.substring(2));
        }
        continue;
      }
      if (line.startsWith("body ")) {
        if (last != null && last.type == Type.REQ) {
          last.body = unb64(line.substring(5));
        }
        continue;
      }
      String[] parts = line.split(" ", -1);
      StreamEvent e;
      switch (parts[0]) {
        case "req":
          e = new StreamEvent(Type.REQ);
          e.id = num(parts, 1);
          e.method = text(parts, 2);
          e.url = text(parts, 3);
          String t = field(parts, "type");
          e.kind = t == null ? "other" : t;
          e.nav = "1".equals(field(parts, "nav"));
          e.mainFrame = !"sub".equals(field(parts, "frame"));
          break;
        case "res":
          e = new StreamEvent(Type.RES);
          e.id = num(parts, 1);
          e.status = (int) num(parts, 2);
          e.url = text(parts, 3);
          e.reason = joinFrom(parts, 4);
          break;
        case "fin":
          e = new StreamEvent(Type.FIN);
          e.id = num(parts, 1);
          break;
        case "fail":
          e = new StreamEvent(Type.FAIL);
          e.id = num(parts, 1);
          e.error = joinFrom(parts, 2);
          break;
        case "page":
          e = new StreamEvent(Type.PAGE);
          e.opener = text(parts, 1);
          e.page = text(parts, 2);
          e.url = text(parts, 3);
          break;
        case "close":
          e = new StreamEvent(Type.CLOSE);
          e.page = text(parts, 1);
          break;
        case "crash":
          e = new StreamEvent(Type.CRASH);
          e.page = text(parts, 1);
          break;
        case "dialog":
          e = new StreamEvent(Type.DIALOG);
          e.page = text(parts, 1);
          e.id = num(parts, 2);
          e.kind = text(parts, 3);
          e.message = unb64Text(text(parts, 4));
          e.defaultValue = unb64Text(text(parts, 5));
          break;
        case "ev":
          e = new StreamEvent(Type.EV);
          e.page = text(parts, 1);
          try {
            List<Object> evs = Json.asList(Json.parse(unb64Text(text(parts, 2))));
            e.events = evs == null ? new ArrayList<>() : evs;
          } catch (IllegalArgumentException ex) {
            e.events = new ArrayList<>();
          }
          break;
        case "sw":
          e = new StreamEvent(Type.SW);
          try {
            e.info = Json.parse(unb64Text(text(parts, 1)));
          } catch (IllegalArgumentException ex) {
            e.info = null;
          }
          break;
        case "download":
          e = new StreamEvent(Type.DOWNLOAD);
          e.page = text(parts, 1);
          e.id = num(parts, 2);
          e.filename = unb64Text(text(parts, 3));
          e.size = num(parts, 4);
          e.mime = unb64Text(text(parts, 5));
          e.url = unb64Text(text(parts, 6));
          String err = field(parts, "err");
          e.error = err == null ? null : unb64Text(err);
          break;
        default:
          continue;
      }
      out.add(e);
    }
    return out;
  }
}
