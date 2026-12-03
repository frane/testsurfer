package dev.testsurfer;

import java.util.function.Function;
import java.util.function.Predicate;
import java.util.regex.Pattern;

/** A URL matcher for routes and waits: an exact URL, a {@code **} glob, a pattern, or a predicate. */
final class UrlMatcher {
  private final String exact;
  private final Pattern re;
  private final Predicate<String> test;

  private UrlMatcher(String exact, Pattern re, Predicate<String> test) {
    this.exact = exact;
    this.re = re;
    this.test = test;
  }

  /** {@code m} (a String, Pattern or Predicate of String), resolved against the base URL when relative. */
  @SuppressWarnings("unchecked")
  static UrlMatcher of(Object m, Function<String, String> resolve) {
    if (m instanceof Predicate) {
      return new UrlMatcher(null, null, (Predicate<String>) m);
    }
    TextMatch t = TextMatch.of(m);
    if (t.isRegex()) {
      return new UrlMatcher(null, compile(t.source, t.flags), null);
    }
    String s = t.text;
    String pattern = s.startsWith("*") || s.contains("://") ? s : resolve.apply(s);
    if (pattern.contains("*") || pattern.contains("{")) {
      return new UrlMatcher(null, Pattern.compile(globToRegex(pattern)), null);
    }
    return new UrlMatcher(pattern, null, null);
  }

  static Pattern compile(String source, String flags) {
    int f = 0;
    if (flags.contains("i")) {
      f |= Pattern.CASE_INSENSITIVE | Pattern.UNICODE_CASE;
    }
    if (flags.contains("m")) {
      f |= Pattern.MULTILINE;
    }
    if (flags.contains("s")) {
      f |= Pattern.DOTALL;
    }
    try {
      return Pattern.compile(source, f);
    } catch (java.util.regex.PatternSyntaxException e) {
      throw TestsurferException.usage("bad URL pattern /" + source + "/" + flags + ": " + e.getDescription());
    }
  }

  boolean matches(String url) {
    if (exact != null) {
      return exact.equals(url);
    }
    if (re != null) {
      return re.matcher(url).find();
    }
    return test != null && test.test(url);
  }

  /**
   * A Playwright URL glob as a regular expression source (valid in Java and
   * JavaScript): {@code **} any characters, {@code *} any but {@code /},
   * {@code {a,b}} alternatives.
   */
  static String globToRegex(String glob) {
    StringBuilder out = new StringBuilder("^");
    boolean inGroup = false;
    int i = 0;
    while (i < glob.length()) {
      char c = glob.charAt(i);
      if (c == '\\' && i + 1 < glob.length()) {
        // A backslash makes the next character literal.
        i++;
        char next = glob.charAt(i);
        if ("\\^$.|?+()[]{}*".indexOf(next) >= 0) {
          out.append('\\');
        }
        out.append(next);
      } else if (c == '*' && i + 1 < glob.length() && glob.charAt(i + 1) == '*') {
        out.append(".*");
        i++;
        // **/ also matches nothing, so **/api matches /api.
        if (i + 1 < glob.length() && glob.charAt(i + 1) == '/') {
          out.append("/?");
          i++;
        }
      } else if (c == '*') {
        out.append("[^/]*");
      } else if (c == '{') {
        inGroup = true;
        out.append('(');
      } else if (c == '}' && inGroup) {
        inGroup = false;
        out.append(')');
      } else if (c == ',' && inGroup) {
        out.append('|');
      } else if ("\\^$.|?+()[]".indexOf(c) >= 0) {
        out.append('\\').append(c);
      } else {
        out.append(c);
      }
      i++;
    }
    return out.append('$').toString();
  }
}
