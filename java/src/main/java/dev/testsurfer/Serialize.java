package dev.testsurfer;

import java.math.BigInteger;
import java.time.Instant;
import java.util.ArrayList;
import java.util.Collection;
import java.util.Date;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * Values between Java and the page, in the page engine's tagged form
 * (vibesurfer {@code engine/src/serialize.js}): JSON, with
 * {@code { "$t": tag, "v": ... }} for what JSON cannot say.
 */
final class Serialize {
  private Serialize() {}

  /** Encode an argument for the page. */
  static Object encode(Object v) {
    if (v == null || v instanceof String || v instanceof Boolean || v instanceof Character) {
      return v instanceof Character ? v.toString() : v;
    }
    if (v instanceof JSHandle) {
      return Json.obj("$t", "h", "v", ((JSHandle) v).id());
    }
    if (v instanceof Js.Value) {
      return ((Js.Value) v).tagged;
    }
    if (v instanceof Double || v instanceof Float) {
      double d = ((Number) v).doubleValue();
      if (Double.isNaN(d) || Double.isInfinite(d)) {
        return Js.number(d).tagged;
      }
      if (d == 0 && 1 / d < 0) {
        return Json.obj("$t", "n", "v", "-0");
      }
      return v;
    }
    if (v instanceof BigInteger) {
      return Json.obj("$t", "b", "v", v.toString());
    }
    if (v instanceof Number) {
      return v;
    }
    if (v instanceof Date) {
      return Json.obj("$t", "d", "v", Instant.ofEpochMilli(((Date) v).getTime()).toString());
    }
    if (v instanceof Instant) {
      return Js.date((Instant) v).tagged;
    }
    if (v instanceof Pattern) {
      Pattern p = (Pattern) v;
      return Json.obj("$t", "r", "v", List.of(p.pattern(), TextMatch.flagsOf(p)));
    }
    if (v instanceof Map) {
      Map<String, Object> fields = new LinkedHashMap<>();
      for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) {
        fields.put(String.valueOf(e.getKey()), encode(e.getValue()));
      }
      return Json.obj("$t", "o", "v", fields);
    }
    if (v instanceof Collection) {
      List<Object> out = new ArrayList<>();
      for (Object x : (Collection<?>) v) {
        out.add(encode(x));
      }
      return out;
    }
    if (v.getClass().isArray()) {
      List<Object> out = new ArrayList<>();
      int n = java.lang.reflect.Array.getLength(v);
      for (int i = 0; i < n; i++) {
        out.add(encode(java.lang.reflect.Array.get(v, i)));
      }
      return out;
    }
    if (v instanceof Enum) {
      return ((Enum<?>) v).name();
    }
    throw TestsurferException.usage("evaluate: an argument of type " + v.getClass().getName() + " cannot be passed to the page");
  }

  /**
   * Decode a value from the page. What JSON cannot hold comes back as its
   * nearest JSON form: undefined, NaN and the infinities as null, dates as ISO
   * strings, regexes as {@code /source/flags}, maps as maps (or key-value pairs
   * when a key is not a string), sets as lists, DOM nodes and windows as empty
   * maps (as Playwright does).
   */
  static Object decode(Object v) {
    if (v instanceof List) {
      List<Object> out = new ArrayList<>();
      for (Object x : (List<?>) v) {
        out.add(decode(x));
      }
      return out;
    }
    Map<String, Object> o = Json.asMap(v);
    if (o == null) {
      return v;
    }
    Object tag = o.get("$t");
    Object inner = o.get("v");
    if (!(tag instanceof String)) {
      Map<String, Object> out = new LinkedHashMap<>();
      for (Map.Entry<String, Object> e : o.entrySet()) {
        out.put(e.getKey(), decode(e.getValue()));
      }
      return out;
    }
    switch ((String) tag) {
      case "u":
        return null;
      case "n":
        return "-0".equals(inner) ? -0.0 : null;
      case "b":
      case "d":
      case "url":
        return inner;
      case "r":
        {
          List<Object> p = Json.asList(inner);
          String src = p != null && p.size() > 0 && p.get(0) instanceof String ? (String) p.get(0) : "";
          String flags = p != null && p.size() > 1 && p.get(1) instanceof String ? (String) p.get(1) : "";
          return "/" + src + "/" + flags;
        }
      case "e":
        return Json.obj("name", Json.get(inner, "name"), "message", Json.get(inner, "message"));
      case "node":
      case "win":
      case "cyc":
        return new LinkedHashMap<String, Object>();
      case "map":
        {
          List<Object[]> pairs = new ArrayList<>();
          boolean allStrings = true;
          List<Object> items = Json.asList(inner);
          if (items != null) {
            for (Object p : items) {
              List<Object> kv = Json.asList(p);
              if (kv == null || kv.size() < 2) {
                continue;
              }
              Object k = decode(kv.get(0));
              allStrings &= k instanceof String;
              pairs.add(new Object[] {k, decode(kv.get(1))});
            }
          }
          if (allStrings) {
            Map<String, Object> out = new LinkedHashMap<>();
            for (Object[] p : pairs) {
              out.put((String) p[0], p[1]);
            }
            return out;
          }
          List<Object> out = new ArrayList<>();
          for (Object[] p : pairs) {
            List<Object> pair = new ArrayList<>();
            pair.add(p[0]);
            pair.add(p[1]);
            out.add(pair);
          }
          return out;
        }
      case "set":
        {
          List<Object> out = new ArrayList<>();
          List<Object> items = Json.asList(inner);
          if (items != null) {
            for (Object x : items) {
              out.add(decode(x));
            }
          }
          return out;
        }
      case "o":
        {
          Map<String, Object> out = new LinkedHashMap<>();
          Map<String, Object> m = Json.asMap(inner);
          if (m != null) {
            for (Map.Entry<String, Object> e : m.entrySet()) {
              out.put(e.getKey(), decode(e.getValue()));
            }
          }
          return out;
        }
      default:
        return v;
    }
  }

  /** A string literal for a JavaScript expression. */
  static String jsString(String s) {
    return Json.quote(s);
  }
}
