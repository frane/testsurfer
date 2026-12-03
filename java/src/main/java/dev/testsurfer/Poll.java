package dev.testsurfer;

import java.util.function.Supplier;

/** A value assertion that polls; see {@link PlaywrightAssertions#expectPoll}. */
public final class Poll<T> {
  private final Supplier<T> read;
  private double timeoutMs = 5000;
  private long[] intervals = {100, 250, 500, 1000};

  Poll(Supplier<T> read) {
    this.read = read;
  }

  /** Poll this long (milliseconds). Default 5 s. */
  public Poll<T> withTimeout(double ms) {
    this.timeoutMs = ms;
    return this;
  }

  /** Pauses between reads, in milliseconds; the last repeats. */
  public Poll<T> withIntervals(long... intervals) {
    if (intervals.length > 0) {
      this.intervals = intervals.clone();
    }
    return this;
  }

  static boolean same(Object a, Object b) {
    if (a instanceof Number && b instanceof Number) {
      return ((Number) a).doubleValue() == ((Number) b).doubleValue();
    }
    return java.util.Objects.equals(a, b);
  }

  static String show(Object v) {
    return v instanceof String ? Json.quote((String) v) : String.valueOf(v);
  }

  /** Wait until the value equals {@code want}. */
  public void toEqual(T want) {
    long deadline = System.nanoTime() + (long) (timeoutMs * 1e6);
    String received = "nothing";
    for (int attempt = 0; ; attempt++) {
      try {
        T v = read.get();
        if (same(v, want)) {
          return;
        }
        received = show(v);
      } catch (RuntimeException e) {
        received = "error: " + e.getMessage();
      }
      if (System.nanoTime() >= deadline) {
        break;
      }
      Tasks.sleep(intervals[Math.min(attempt, intervals.length - 1)]);
    }
    throw new AssertionFailedError(
        "expect.poll: Timeout " + (long) timeoutMs + "ms exceeded.\n\nExpected: " + show(want) + "\nReceived: " + received + "\n");
  }
}
