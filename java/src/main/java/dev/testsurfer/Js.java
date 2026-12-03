package dev.testsurfer;

import java.time.Instant;
import java.util.List;

/**
 * JavaScript values JSON has no form for, as {@code evaluate} arguments:
 * {@code page.evaluate("({ d }) => d.getUTCFullYear()", Map.of("d", Js.date("2024-01-01T00:00:00Z")))}.
 *
 * <p>{@link java.util.Date}, {@link Instant}, {@link java.math.BigInteger} and
 * {@link java.util.regex.Pattern} arguments are converted the same way.
 * Results come back as their nearest JSON form: a date as its ISO string, a
 * {@code BigInt} as its decimal string.
 */
public final class Js {
  private Js() {}

  /** A value already in the page's tagged form. */
  public static final class Value {
    final Object tagged;

    Value(Object tagged) {
      this.tagged = tagged;
    }

    @Override
    public String toString() {
      return Json.stringify(tagged);
    }
  }

  /** {@code undefined}. */
  public static Value undefined() {
    return new Value(Json.obj("$t", "u"));
  }

  /** A {@code Date} from an ISO 8601 string, e.g. {@code 2024-01-01T00:00:00.000Z}. */
  public static Value date(String iso) {
    return new Value(Json.obj("$t", "d", "v", iso));
  }

  /** A {@code Date} at an instant. */
  public static Value date(Instant at) {
    return dateMs(at.toEpochMilli());
  }

  /** A {@code Date} at {@code ms} milliseconds since the epoch. */
  public static Value dateMs(long ms) {
    return new Value(Json.obj("$t", "d", "v", isoFromMs(ms)));
  }

  /** A {@code BigInt} from its decimal digits. */
  public static Value bigint(String digits) {
    return new Value(Json.obj("$t", "b", "v", digits));
  }

  /** A {@code RegExp}. */
  public static Value regex(String source, String flags) {
    return new Value(Json.obj("$t", "r", "v", List.of(source, flags)));
  }

  /** {@code NaN}, {@code Infinity} or {@code -Infinity}; other numbers as they are. */
  public static Value number(double v) {
    if (Double.isNaN(v)) {
      return new Value(Json.obj("$t", "n", "v", "NaN"));
    }
    if (Double.isInfinite(v)) {
      return new Value(Json.obj("$t", "n", "v", v > 0 ? "Infinity" : "-Infinity"));
    }
    return new Value(v);
  }

  /** {@code ms} since the epoch as {@code YYYY-MM-DDTHH:MM:SS.mmmZ}, as JavaScript prints a date. */
  static String isoFromMs(long ms) {
    Instant t = Instant.ofEpochMilli(ms);
    java.time.ZonedDateTime z = t.atZone(java.time.ZoneOffset.UTC);
    return String.format(
        "%04d-%02d-%02dT%02d:%02d:%02d.%03dZ",
        z.getYear(), z.getMonthValue(), z.getDayOfMonth(), z.getHour(), z.getMinute(), z.getSecond(), Math.floorMod(ms, 1000));
  }
}
