package dev.testsurfer;

import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;

/**
 * A text to match: a string, or a regular expression. The page evaluates
 * patterns as JavaScript regular expressions, so a {@link Pattern} is sent as
 * its source and its flags ({@code CASE_INSENSITIVE} as {@code i},
 * {@code MULTILINE} as {@code m}, {@code DOTALL} as {@code s}).
 */
final class TextMatch {
  final String text;
  final String source;
  final String flags;

  private TextMatch(String text, String source, String flags) {
    this.text = text;
    this.source = source;
    this.flags = flags;
  }

  static TextMatch text(String s) {
    return new TextMatch(s, null, null);
  }

  static TextMatch regex(String source, String flags) {
    return new TextMatch(null, source, flags == null ? "" : flags);
  }

  static TextMatch of(Pattern p) {
    return regex(p.pattern(), flagsOf(p));
  }

  /** A String or a Pattern. */
  static TextMatch of(Object o) {
    if (o instanceof TextMatch) {
      return (TextMatch) o;
    }
    if (o instanceof Pattern) {
      return of((Pattern) o);
    }
    if (o instanceof String) {
      return text((String) o);
    }
    throw TestsurferException.usage("expected a String or a Pattern, got " + (o == null ? "null" : o.getClass().getSimpleName()));
  }

  static String flagsOf(Pattern p) {
    StringBuilder f = new StringBuilder();
    if ((p.flags() & Pattern.DOTALL) != 0) {
      f.append('s');
    }
    if ((p.flags() & Pattern.CASE_INSENSITIVE) != 0) {
      f.append('i');
    }
    if ((p.flags() & Pattern.MULTILINE) != 0) {
      f.append('m');
    }
    return f.toString();
  }

  boolean isRegex() {
    return source != null;
  }

  /** As a literal in Playwright's notation: {@code 'text'} or {@code /source/flags}. */
  String literal() {
    return isRegex() ? "/" + source + "/" + flags : Chain.quote(text);
  }

  /** The engine's matcher form; {@code exact} applies to strings only. */
  Map<String, Object> wire(boolean exact) {
    return isRegex() ? Json.obj("re", List.of(source, flags)) : Json.obj("s", text, "exact", exact);
  }

  /** The assertion engine's form (no {@code exact}). */
  Map<String, Object> wirePlain() {
    return isRegex() ? Json.obj("re", List.of(source, flags)) : Json.obj("s", text);
  }

  @Override
  public boolean equals(Object o) {
    if (!(o instanceof TextMatch)) {
      return false;
    }
    TextMatch t = (TextMatch) o;
    return java.util.Objects.equals(text, t.text) && java.util.Objects.equals(source, t.source) && java.util.Objects.equals(flags, t.flags);
  }

  @Override
  public int hashCode() {
    return java.util.Objects.hash(text, source, flags);
  }

  @Override
  public String toString() {
    return literal();
  }
}
