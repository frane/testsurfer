package dev.testsurfer;

import java.util.ArrayList;
import java.util.List;

/** Failure messages for web-first assertions, in Playwright's layout. */
final class Expect {
  private Expect() {}

  /** What a matcher's header and lines print. */
  static final class Spec {
    final String name;
    /** What goes in the parentheses: {@code expected} or nothing. */
    final String arg;
    final String expected;
    String expectedLabel;
    String receivedLabel;

    Spec(String name, String arg, String expected) {
      this.name = name;
      this.arg = arg;
      this.expected = expected;
    }

    Spec labels(String expected, String received) {
      this.expectedLabel = expected;
      this.receivedLabel = received;
      return this;
    }
  }

  /** One reading of the page, as a failure prints it. */
  static final class Sample {
    boolean found;
    String received;
    /** Replaces the Expected/Received lines (array matchers). */
    String diff;
    List<String> log;

    static Sample of(String received) {
      Sample s = new Sample();
      s.found = true;
      s.received = received;
      return s;
    }
  }

  /** A string as Playwright shows a value: JSON for strings, {@code /re/} for patterns. */
  static String showText(TextMatch t) {
    return t.isRegex() ? t.literal() : Json.quote(t.text);
  }

  static String show(Object v) {
    return Json.stringify(v);
  }

  /** Playwright's text normalization: zero-width characters out, whitespace collapsed. */
  static String normalize(String s) {
    String t = s.replace("​", "").replace("­", "").strip();
    return t.isEmpty() ? "" : String.join(" ", t.split("(?U)\\s+"));
  }

  /** A jest-style diff of two string lists, as Playwright prints array mismatches. */
  static String arrayDiff(List<TextMatch> expected, List<String> received, List<Boolean> matched) {
    List<String> lines = new ArrayList<>();
    int minus = 0;
    int plus = 0;
    for (int i = 0; i < Math.max(expected.size(), received.size()); i++) {
      String e = i < expected.size() ? showText(expected.get(i)) : null;
      String r = i < received.size() ? Json.quote(received.get(i)) : null;
      if (e != null && r != null && i < matched.size() && matched.get(i)) {
        lines.add("    " + r + ",");
        continue;
      }
      if (e != null) {
        lines.add("-   " + e + ",");
        minus++;
      }
      if (r != null) {
        lines.add("+   " + r + ",");
        plus++;
      }
    }
    List<String> out = new ArrayList<>();
    out.add("- Expected  - " + minus);
    out.add("+ Received  + " + plus);
    out.add("");
    out.add("  Array [");
    out.addAll(lines);
    out.add("  ]");
    return String.join("\n", out);
  }

  /** An array matcher's printed result: a diff, or plain lines when negated. */
  static Sample arrayOut(List<TextMatch> expected, List<String> received, List<Boolean> matched, boolean negated) {
    Sample s = new Sample();
    s.found = true;
    if (negated) {
      s.received = Json.stringify(received);
    } else {
      s.diff = arrayDiff(expected, received, matched);
    }
    return s;
  }

  static List<String> resolvedLog(long n) {
    List<String> l = new ArrayList<>();
    l.add("locator resolved to " + n + " element" + (n == 1 ? "" : "s"));
    return l;
  }

  static String listJson(List<TextMatch> items) {
    List<String> shown = new ArrayList<>();
    for (TextMatch t : items) {
      shown.add(t.isRegex() ? t.literal() : t.text);
    }
    return Json.stringify(shown);
  }

  private static String padRight(String s, int w) {
    StringBuilder b = new StringBuilder(s);
    while (b.length() < w) {
      b.append(' ');
    }
    return b.toString();
  }

  /** The failure message, in Playwright's layout. */
  static String render(String subject, String locator, Spec spec, boolean negated, double timeoutMs, Sample last, String error, String custom) {
    String not = negated ? "not." : "";
    long ms = (long) timeoutMs;
    List<String> out = new ArrayList<>();
    if (custom != null) {
      out.add(custom);
      out.add("");
    }
    out.add("expect(" + subject + ")." + not + spec.name + "(" + spec.arg + ") failed");
    out.add("");
    String expected = (negated && !spec.expected.startsWith("predicate to") ? "not " : "") + spec.expected;
    if (error != null) {
      if (locator != null) {
        out.add("Locator: " + locator);
      }
      out.add("Expected: " + expected);
      out.add(error);
    } else if (last == null || !last.found) {
      if (locator != null) {
        out.add("Locator: " + locator);
      }
      out.add("Expected: " + expected);
      out.add("Timeout: " + ms + "ms");
      out.add("Error: element(s) not found");
    } else if (last.diff != null) {
      if (locator != null) {
        out.add("Locator: " + locator);
      }
      out.add("Timeout: " + ms + "ms");
      out.add(last.diff);
    } else {
      String received = last.received == null ? "" : last.received;
      String el = spec.expectedLabel == null ? "Expected" : spec.expectedLabel;
      String rl = spec.receivedLabel == null ? "Received" : spec.receivedLabel;
      if (el.equals("Expected") && rl.equals("Received")) {
        if (locator != null) {
          out.add("Locator:  " + locator);
        }
        out.add("Expected: " + expected);
        out.add("Received: " + received);
        out.add("Timeout:  " + ms + "ms");
      } else {
        // Playwright aligns the two values, except in a negated message.
        int w = negated ? 0 : Math.max(el.length(), rl.length()) + 2;
        if (locator != null) {
          out.add("Locator: " + locator);
        }
        out.add((w > 0 ? padRight(el + ":", w) : el + ": ") + expected);
        out.add((w > 0 ? padRight(rl + ":", w) : rl + ": ") + received);
        out.add("Timeout: " + ms + "ms");
      }
    }
    List<String> log = new ArrayList<>();
    log.add("Expect \"" + (negated ? "not " : "") + spec.name + "\" with timeout " + ms + "ms");
    if (locator != null) {
      log.add("waiting for " + locator);
    }
    if (last != null && last.log != null) {
      log.addAll(last.log);
    }
    if (last != null && error == null && last.found && last.diff == null && last.received != null) {
      String r = last.received;
      String v = r.startsWith("\"") || r.startsWith("[") || r.startsWith("{") ? r : Json.quote(r);
      log.add("  - unexpected value " + v);
    }
    out.add("");
    out.add("Call log:");
    for (String l : log) {
      out.add(l.startsWith("  ") ? "  " + l : "  - " + l);
    }
    out.add("");
    return String.join("\n", out);
  }

  /** An error during an assertion as one {@code Error: ...} line, and whether it is fatal. */
  static Object[] errorLine(TestsurferException e) {
    String m = e.getMessage() == null ? "" : e.getMessage();
    boolean fatal = e.kind() == ErrorKind.STRICT_MODE || m.startsWith("Error: ");
    String msg = m.replaceAll("\n+$", "");
    // "locator.x: Error: ..." and "Error: ..." both print as one "Error: ..." line.
    String bare = msg;
    int i = msg.indexOf(": Error: ");
    if (i >= 0 && !msg.substring(0, i).contains(" ")) {
      bare = msg.substring(i + 2);
    }
    if (bare.startsWith("Error: ")) {
      return new Object[] {bare, fatal};
    }
    String stripped = bare;
    int j = bare.indexOf(": ");
    if (j >= 0 && !bare.substring(0, j).contains(" ")) {
      stripped = bare.substring(j + 2);
    }
    return new Object[] {"Error: " + stripped, fatal};
  }
}
