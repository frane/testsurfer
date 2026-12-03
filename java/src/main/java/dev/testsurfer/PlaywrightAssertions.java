package dev.testsurfer;

import java.util.function.Supplier;

/**
 * The entry points of web-first assertions, as Playwright for Java names them:
 * {@code assertThat(locator).isVisible()}, {@code assertThat(page).hasTitle("Home")}.
 */
public final class PlaywrightAssertions {
  static volatile Double defaultTimeout;

  private PlaywrightAssertions() {}

  /** Assertions on a locator. */
  public static LocatorAssertions assertThat(Locator locator) {
    return new LocatorAssertions(locator, false, null);
  }

  /** Assertions on a page. */
  public static PageAssertions assertThat(Page page) {
    return new PageAssertions(page, false);
  }

  /** Assertions on an API response. */
  public static APIResponseAssertions assertThat(APIResponse response) {
    return new APIResponseAssertions(response, false);
  }

  /** How long assertions poll, in milliseconds, for every page; null goes back to the launch option. */
  public static void setDefaultAssertionTimeout(Double ms) {
    defaultTimeout = ms;
  }

  /**
   * Poll {@code read} until its value passes, as Playwright's {@code expect.poll}:
   * {@code expectPoll(() -> page.title()).toEqual("Done")}.
   */
  public static <T> Poll<T> expectPoll(Supplier<T> read) {
    return new Poll<>(read);
  }
}
