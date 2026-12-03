package dev.testsurfer;

import java.util.List;
import java.util.regex.Pattern;

/** Web-first assertions on a page: its URL and title. */
public final class PageAssertions {
  private static final long[] BACKOFF = {0, 20, 50, 100, 100, 250};

  private final Page page;
  private final boolean negated;

  PageAssertions(Page page, boolean negated) {
    this.page = page;
    this.negated = negated;
  }

  /** The opposite assertion. */
  public PageAssertions not() {
    return new PageAssertions(page, !negated);
  }

  public static class HasURLOptions extends LocatorAssertions.TimeoutOptions<HasURLOptions> {}

  public static class HasTitleOptions extends LocatorAssertions.TimeoutOptions<HasTitleOptions> {}

  private double budget(LocatorAssertions.TimeoutOptions<?> o) {
    if (o != null && o.timeout != null) {
      return o.timeout;
    }
    Double d = PlaywrightAssertions.defaultTimeout;
    return d != null ? d : page.expectTimeout;
  }

  /**
   * Poll {@code expr} (a page expression yielding {@code [value, pass]}) until it
   * passes, or fails when negated. The test runs in the page, so a pattern is a
   * JavaScript regular expression, as everywhere else.
   */
  private void poll(Expect.Spec spec, String expr, double budget) {
    long deadline = System.nanoTime() + (long) (budget * 1e6);
    String last = null;
    for (int attempt = 0; ; attempt++) {
      try {
        List<Object> r = Json.asList(page.evaluate(expr));
        if (r != null && r.size() == 2) {
          boolean pass = Boolean.TRUE.equals(r.get(1));
          if (pass != negated) {
            return;
          }
          last = String.valueOf(r.get(0));
        }
      } catch (TestsurferException ignored) {
        // A navigation under the read: try again.
      }
      if (System.nanoTime() >= deadline) {
        break;
      }
      Tasks.sleep(BACKOFF[Math.min(attempt, BACKOFF.length - 1)]);
    }
    Expect.Sample sample = last == null ? null : Expect.Sample.of(Json.quote(last));
    throw new AssertionFailedError(Expect.render("page", null, spec, negated, budget, sample, null, null));
  }

  /** The page URL equals {@code expected} (resolved against the base URL). */
  public void hasURL(String expected) {
    hasURL(expected, new HasURLOptions());
  }

  public void hasURL(String expected, HasURLOptions o) {
    url(TextMatch.text(page.resolveUrl(expected)), o);
  }

  public void hasURL(Pattern expected) {
    hasURL(expected, new HasURLOptions());
  }

  public void hasURL(Pattern expected, HasURLOptions o) {
    url(TextMatch.of(expected), o);
  }

  private void url(TextMatch expected, HasURLOptions o) {
    Expect.Spec spec = new Expect.Spec("toHaveURL", "expected", Expect.showText(expected));
    poll(spec, pageTest("location.href", expected, false), budget(o));
  }

  /** The document title equals {@code expected} (whitespace-normalized). */
  public void hasTitle(String expected) {
    hasTitle(expected, new HasTitleOptions());
  }

  public void hasTitle(String expected, HasTitleOptions o) {
    title(TextMatch.text(expected), o);
  }

  public void hasTitle(Pattern expected) {
    hasTitle(expected, new HasTitleOptions());
  }

  public void hasTitle(Pattern expected, HasTitleOptions o) {
    title(TextMatch.of(expected), o);
  }

  private void title(TextMatch expected, HasTitleOptions o) {
    Expect.Spec spec = new Expect.Spec("toHaveTitle", "expected", Expect.showText(expected));
    poll(spec, pageTest("document.title", expected, true), budget(o));
  }

  /** The page looks like its baseline {@code name} (see {@link Snapshots}). */
  public void hasScreenshot(String name) {
    hasScreenshot(name, new Snapshots.Options());
  }

  public void hasScreenshot(String name, Snapshots.Options options) {
    if (negated) {
      throw TestsurferException.usage("toHaveScreenshot cannot be negated");
    }
    double budget = options.timeout != null ? options.timeout : budget(null);
    boolean full = options.fullPage;
    Snapshots.assertScreenshot("page", name, options, budget, () -> page.screenshot(new Page.ScreenshotOptions().setFullPage(full)));
  }

  /**
   * A page expression yielding {@code [value, matches]} for {@code valueExpr}
   * against {@code want}: whitespace-normalized when {@code normalized}, a pattern
   * tested as a JavaScript regular expression.
   */
  static String pageTest(String valueExpr, TextMatch want, boolean normalized) {
    String norm = "(function(s){return String(s).replace(/[\\u200b\\u00ad]/g,'').trim().replace(/\\s+/g,' ');})";
    String test;
    if (want.isRegex()) {
      test = "new RegExp(" + Json.quote(want.source) + ", " + Json.quote(want.flags) + ").test(v)";
    } else if (normalized) {
      test = norm + "(v) === " + norm + "(" + Json.quote(want.text) + ")";
    } else {
      test = "v === " + Json.quote(want.text);
    }
    return "(function(){var v=" + valueExpr + ";return [v, " + test + "];})()";
  }
}
