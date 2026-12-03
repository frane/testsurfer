package dev.testsurfer;

import java.util.ArrayList;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;

/**
 * One request line to the daemon: a primitive, positional arguments, and
 * flags (sorted by name, as vibesurfer's own client writes them).
 */
final class WireRequest {
  final String primitive;
  final List<String> args = new ArrayList<>();
  /** A null value is a bare flag ({@code --full-page}). */
  final Map<String, String> flags = new TreeMap<>();

  WireRequest(String primitive) {
    this.primitive = primitive;
  }

  WireRequest arg(Object value) {
    args.add(String.valueOf(value));
    return this;
  }

  WireRequest flag(String name) {
    flags.put(name, null);
    return this;
  }

  WireRequest flag(String name, Object value) {
    flags.put(name, String.valueOf(value));
    return this;
  }

  /** The request as one wire line, trailing newline included. */
  String encode() {
    StringBuilder out = new StringBuilder(primitive);
    for (String a : args) {
      out.append(' ').append(quoteArg(escape(a)));
    }
    for (Map.Entry<String, String> f : flags.entrySet()) {
      out.append(" --").append(f.getKey());
      if (f.getValue() != null) {
        out.append('=').append(quoteArg(escape(f.getValue())));
      }
    }
    return out.append('\n').toString();
  }

  /**
   * Backslash-escape what the line-framed, quote-aware wire would break on:
   * the backslash, a double quote, and CR, LF and TAB.
   */
  static String escape(String s) {
    boolean plain = true;
    for (int i = 0; i < s.length() && plain; i++) {
      char c = s.charAt(i);
      plain = c != '\\' && c != '"' && c != '\n' && c != '\r' && c != '\t';
    }
    if (plain) {
      return s;
    }
    StringBuilder out = new StringBuilder(s.length() + 8);
    for (int i = 0; i < s.length(); i++) {
      char c = s.charAt(i);
      switch (c) {
        case '\\':
          out.append("\\\\");
          break;
        case '"':
          out.append("\\\"");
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
        default:
          out.append(c);
      }
    }
    return out.toString();
  }

  /** Wrap an escaped value in quotes when it is empty or holds a space or tab. */
  static String quoteArg(String escaped) {
    if (escaped.isEmpty() || escaped.indexOf(' ') >= 0 || escaped.indexOf('\t') >= 0) {
      return "\"" + escaped + "\"";
    }
    return escaped;
  }

  @Override
  public String toString() {
    String line = encode();
    return line.substring(0, line.length() - 1);
  }
}
