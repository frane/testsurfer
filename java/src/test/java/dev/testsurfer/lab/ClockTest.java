package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Clock;
import dev.testsurfer.Page;
import org.junit.jupiter.api.Test;

/** lab/tests/clock.spec.ts */
class ClockTest {
  private static String iso(Page page) {
    return (String) page.evaluate("new Date().toISOString()");
  }

  private static double now(Page page) {
    return ((Number) page.evaluate("Date.now()")).doubleValue();
  }

  @Test
  void installFastForwardAndRunForDriveTimersAndDate() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.clock().install(new Clock.InstallOptions().setTime("2024-02-02T08:00:00Z"));
      page.navigate("/page/timer5.html");
      assertTrue(iso(page).startsWith("2024-02-02T08:00:0"), iso(page));
      assertThat(page.locator("#o")).hasText("wait");
      page.clock().runFor(5100);
      assertThat(page.locator("#o")).hasText("ready");
      page.clock().fastForward("01:00:00");
      assertTrue(iso(page).startsWith("2024-02-02T09:00:"), iso(page));
    }
  }

  @Test
  void pauseAtHoldsTimeResumeLetsItRun() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/timer.html");
      page.clock().pauseAt("2030-01-01T00:00:00Z");
      double a = now(page);
      page.waitForTimeout(200);
      assertEquals(a, now(page));
      page.clock().resume();
      page.waitForTimeout(200);
      assertTrue(now(page) > a);
    }
  }

  @Test
  void setFixedTimeAndSetSystemTime() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.clock().setFixedTime("2020-05-05T00:00:00Z");
      page.navigate("/page/timer.html");
      assertEquals("2020-05-05T00:00:00.000Z", iso(page));
      assertThat(page.locator("#o")).hasText("ready");
    }
  }
}
