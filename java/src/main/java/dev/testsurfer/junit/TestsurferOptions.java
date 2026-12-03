package dev.testsurfer.junit;

import dev.testsurfer.Browser;

/**
 * The options {@link UseTestsurfer} launches with. Subclass it (with a public
 * no-argument constructor) and override what differs.
 */
public class TestsurferOptions {
  /** The browser's options: base URL, timeouts, viewport. */
  public Browser.LaunchOptions launchOptions() {
    return new Browser.LaunchOptions();
  }

  /** Each test's context options. */
  public Browser.NewContextOptions contextOptions() {
    return new Browser.NewContextOptions();
  }
}
