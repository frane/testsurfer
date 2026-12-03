package dev.testsurfer;

import java.lang.reflect.Array;
import java.math.BigDecimal;
import java.math.BigInteger;
import java.util.ArrayList;
import java.util.Collection;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;

/**
 * A small JSON reader and writer, so testsurfer needs no JSON library.
 *
 * <p>Values are plain Java objects: {@code null}, {@link Boolean}, {@link Integer},
 * {@link Long} or {@link Double}, {@link String}, {@link List} and {@link Map}
 * (insertion ordered). Writing also takes arrays, other collections and numbers.
 */
public final class Json {
  private Json() {}

  /** Parse JSON text. */
  public static Object parse(String text) {
    Parser p = new Parser(text);
    p.ws();
    Object v = p.value();
    p.ws();
    if (p.i != text.length()) {
      throw p.fail("trailing characters");
    }
    return v;
  }

  /** JSON text for {@code value}. */
  public static String stringify(Object value) {
    StringBuilder out = new StringBuilder();
    write(out, value);
    return out.toString();
  }

  /** JSON text with two-space indentation. */
  public static String pretty(Object value) {
    StringBuilder out = new StringBuilder();
    writePretty(out, value, 0);
    return out.toString();
  }

  /** A map from alternating keys and values. */
  public static Map<String, Object> obj(Object... kv) {
    Map<String, Object> m = new LinkedHashMap<>();
    for (int i = 0; i + 1 < kv.length; i += 2) {
      m.put((String) kv[i], kv[i + 1]);
    }
    return m;
  }

  /** A JSON string literal, quotes included. */
  public static String quote(String s) {
    StringBuilder out = new StringBuilder(s.length() + 2);
    writeString(out, s);
    return out.toString();
  }

  @SuppressWarnings("unchecked")
  static Map<String, Object> asMap(Object v) {
    return v instanceof Map ? (Map<String, Object>) v : null;
  }

  @SuppressWarnings("unchecked")
  static List<Object> asList(Object v) {
    return v instanceof List ? (List<Object>) v : null;
  }

  static String str(Object v) {
    return v instanceof String ? (String) v : null;
  }

  static Object get(Object obj, String key) {
    Map<String, Object> m = asMap(obj);
    return m == null ? null : m.get(key);
  }

  static String getString(Object obj, String key) {
    return str(get(obj, key));
  }

  static Long getLong(Object obj, String key) {
    Object v = get(obj, key);
    return v instanceof Number ? ((Number) v).longValue() : null;
  }

  static boolean getBool(Object obj, String key) {
    return Boolean.TRUE.equals(get(obj, key));
  }

  // --- writing ---------------------------------------------------------

  private static void write(StringBuilder out, Object v) {
    if (v == null) {
      out.append("null");
    } else if (v instanceof String) {
      writeString(out, (String) v);
    } else if (v instanceof Boolean) {
      out.append(v.toString());
    } else if (v instanceof Number) {
      writeNumber(out, (Number) v);
    } else if (v instanceof Character) {
      writeString(out, v.toString());
    } else if (v instanceof Map) {
      out.append('{');
      boolean first = true;
      for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) {
        if (!first) {
          out.append(',');
        }
        first = false;
        writeString(out, String.valueOf(e.getKey()));
        out.append(':');
        write(out, e.getValue());
      }
      out.append('}');
    } else if (v instanceof Collection) {
      out.append('[');
      boolean first = true;
      for (Object x : (Collection<?>) v) {
        if (!first) {
          out.append(',');
        }
        first = false;
        write(out, x);
      }
      out.append(']');
    } else if (v.getClass().isArray()) {
      out.append('[');
      int n = Array.getLength(v);
      for (int i = 0; i < n; i++) {
        if (i > 0) {
          out.append(',');
        }
        write(out, Array.get(v, i));
      }
      out.append(']');
    } else if (v instanceof Enum) {
      writeString(out, ((Enum<?>) v).name());
    } else {
      writeString(out, v.toString());
    }
  }

  private static void writePretty(StringBuilder out, Object v, int depth) {
    String pad = "  ".repeat(depth + 1);
    if (v instanceof Map && !((Map<?, ?>) v).isEmpty()) {
      out.append("{\n");
      boolean first = true;
      for (Map.Entry<?, ?> e : ((Map<?, ?>) v).entrySet()) {
        if (!first) {
          out.append(",\n");
        }
        first = false;
        out.append(pad);
        writeString(out, String.valueOf(e.getKey()));
        out.append(": ");
        writePretty(out, e.getValue(), depth + 1);
      }
      out.append('\n').append("  ".repeat(depth)).append('}');
    } else if (v instanceof Collection && !((Collection<?>) v).isEmpty()) {
      out.append("[\n");
      boolean first = true;
      for (Object x : (Collection<?>) v) {
        if (!first) {
          out.append(",\n");
        }
        first = false;
        out.append(pad);
        writePretty(out, x, depth + 1);
      }
      out.append('\n').append("  ".repeat(depth)).append(']');
    } else {
      write(out, v);
    }
  }

  static void writeNumber(StringBuilder out, Number n) {
    if (n instanceof Double || n instanceof Float) {
      double d = n.doubleValue();
      if (Double.isNaN(d) || Double.isInfinite(d)) {
        out.append("null");
      } else if (d == Math.rint(d) && Math.abs(d) < 1e15) {
        out.append(d == 0 && 1 / d < 0 ? "-0" : Long.toString((long) d));
      } else {
        out.append(BigDecimal.valueOf(d).stripTrailingZeros().toPlainString());
      }
    } else if (n instanceof BigDecimal) {
      out.append(((BigDecimal) n).toPlainString());
    } else {
      out.append(n.toString());
    }
  }

  private static void writeString(StringBuilder out, String s) {
    out.append('"');
    for (int i = 0; i < s.length(); i++) {
      char c = s.charAt(i);
      switch (c) {
        case '"':
          out.append("\\\"");
          break;
        case '\\':
          out.append("\\\\");
          break;
        case '\n':
          out.append("\\n");
          break;
        case '\r':
          out.append("\\r");
          break;
        case '\t':
          out.append("\\t");
          break;
        case '\b':
          out.append("\\b");
          break;
        case '\f':
          out.append("\\f");
          break;
        default:
          if (c < 0x20 || c == ' ' || c == ' ') {
            out.append(String.format("\\u%04x", (int) c));
          } else {
            out.append(c);
          }
      }
    }
    out.append('"');
  }

  // --- reading ---------------------------------------------------------

  private static final class Parser {
    final String s;
    int i;

    Parser(String s) {
      this.s = s;
    }

    IllegalArgumentException fail(String why) {
      return new IllegalArgumentException("invalid JSON at " + i + ": " + why);
    }

    void ws() {
      while (i < s.length()) {
        char c = s.charAt(i);
        if (c == ' ' || c == '\t' || c == '\n' || c == '\r') {
          i++;
        } else {
          break;
        }
      }
    }

    Object value() {
      if (i >= s.length()) {
        throw fail("unexpected end");
      }
      char c = s.charAt(i);
      switch (c) {
        case '{':
          return object();
        case '[':
          return array();
        case '"':
          return string();
        case 't':
          literal("true");
          return Boolean.TRUE;
        case 'f':
          literal("false");
          return Boolean.FALSE;
        case 'n':
          literal("null");
          return null;
        default:
          if (c == '-' || (c >= '0' && c <= '9')) {
            return number();
          }
          throw fail("unexpected character '" + c + "'");
      }
    }

    void literal(String word) {
      if (!s.startsWith(word, i)) {
        throw fail("expected " + word);
      }
      i += word.length();
    }

    Map<String, Object> object() {
      Map<String, Object> m = new LinkedHashMap<>();
      i++;
      ws();
      if (i < s.length() && s.charAt(i) == '}') {
        i++;
        return m;
      }
      while (true) {
        ws();
        if (i >= s.length() || s.charAt(i) != '"') {
          throw fail("expected a key");
        }
        String k = string();
        ws();
        if (i >= s.length() || s.charAt(i) != ':') {
          throw fail("expected ':'");
        }
        i++;
        ws();
        m.put(k, value());
        ws();
        if (i >= s.length()) {
          throw fail("unexpected end");
        }
        char c = s.charAt(i++);
        if (c == '}') {
          return m;
        }
        if (c != ',') {
          throw fail("expected ',' or '}'");
        }
      }
    }

    List<Object> array() {
      List<Object> a = new ArrayList<>();
      i++;
      ws();
      if (i < s.length() && s.charAt(i) == ']') {
        i++;
        return a;
      }
      while (true) {
        ws();
        a.add(value());
        ws();
        if (i >= s.length()) {
          throw fail("unexpected end");
        }
        char c = s.charAt(i++);
        if (c == ']') {
          return a;
        }
        if (c != ',') {
          throw fail("expected ',' or ']'");
        }
      }
    }

    String string() {
      i++;
      StringBuilder out = null;
      int start = i;
      while (i < s.length()) {
        char c = s.charAt(i);
        if (c == '"') {
          String tail = s.substring(start, i);
          i++;
          return out == null ? tail : out.append(tail).toString();
        }
        if (c == '\\') {
          if (out == null) {
            out = new StringBuilder();
          }
          out.append(s, start, i);
          i++;
          if (i >= s.length()) {
            throw fail("unexpected end in string");
          }
          char e = s.charAt(i++);
          switch (e) {
            case 'n':
              out.append('\n');
              break;
            case 't':
              out.append('\t');
              break;
            case 'r':
              out.append('\r');
              break;
            case 'b':
              out.append('\b');
              break;
            case 'f':
              out.append('\f');
              break;
            case 'u':
              if (i + 4 > s.length()) {
                throw fail("bad \\u escape");
              }
              out.append((char) Integer.parseInt(s.substring(i, i + 4), 16));
              i += 4;
              break;
            default:
              out.append(e);
          }
          start = i;
        } else {
          i++;
        }
      }
      throw fail("unterminated string");
    }

    Object number() {
      int start = i;
      if (s.charAt(i) == '-') {
        i++;
      }
      boolean fraction = false;
      while (i < s.length()) {
        char c = s.charAt(i);
        if (c >= '0' && c <= '9') {
          i++;
        } else if (c == '.' || c == 'e' || c == 'E' || c == '+' || c == '-') {
          fraction = true;
          i++;
        } else {
          break;
        }
      }
      String t = s.substring(start, i);
      if (!fraction) {
        BigInteger b = new BigInteger(t);
        if (b.bitLength() < 32) {
          return b.intValue();
        }
        if (b.bitLength() < 64) {
          return b.longValue();
        }
        return b.doubleValue();
      }
      if (t.equals("-0")) {
        return -0.0;
      }
      return Double.parseDouble(t);
    }
  }
}
