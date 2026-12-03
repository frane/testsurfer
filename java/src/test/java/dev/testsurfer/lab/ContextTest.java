package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertNotEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Browser;
import dev.testsurfer.Json;
import dev.testsurfer.Locator;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.ColorScheme;
import dev.testsurfer.options.Geolocation;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

/** lab/tests/context.spec.ts */
class ContextTest {
  @SuppressWarnings("unchecked")
  private static Map<String, Object> echoHeaders(Page page) {
    return (Map<String, Object>) page.evaluate("fetch('/api/echo-headers').then(r => r.json())");
  }

  private static double num(Object v) {
    return ((Number) v).doubleValue();
  }

  @Test
  void colorSchemeLocaleTimezoneAndUserAgentFromOptions() {
    try (Lab l =
        Lab.open(
            new Browser.NewContextOptions()
                .setColorScheme(ColorScheme.DARK)
                .setLocale("de-DE")
                .setTimezoneId("Asia/Tokyo")
                .setUserAgent("LabAgent/1.0"))) {
      Page page = l.page;
      page.navigate("/network/headers.html");
      assertEquals(true, page.evaluate("matchMedia('(prefers-color-scheme: dark)').matches"));
      assertEquals("de-DE", page.evaluate("navigator.language"));
      assertEquals("1.234,5", page.evaluate("(1234.5).toLocaleString()"));
      assertEquals("Asia/Tokyo", page.evaluate("Intl.DateTimeFormat().resolvedOptions().timeZone"));
      assertEquals(9, page.evaluate("new Date(Date.UTC(2024, 0, 1, 0, 0)).getHours()"));
      assertEquals("2024-01-01T00:00:00.000Z", page.evaluate("new Date(2024, 0, 1, 9, 0).toISOString()"));
      assertEquals(-540, page.evaluate("new Date(Date.UTC(2024, 0, 1)).getTimezoneOffset()"));
      assertEquals("LabAgent/1.0", page.evaluate("navigator.userAgent"));
      Map<String, Object> sent = echoHeaders(page);
      assertEquals("LabAgent/1.0", sent.get("user-agent"));
      assertTrue(String.valueOf(sent.get("accept-language")).contains("de-DE"), Json.stringify(sent));
    }
  }

  @Test
  void geolocationWithAGrantedPermission() {
    try (Lab l = Lab.open(new Browser.NewContextOptions().setGeolocation(52.52, 13.4).setPermissions(List.of("geolocation")))) {
      Page page = l.page;
      page.navigate("/network/headers.html");
      String here =
          "new Promise((ok, err) => navigator.geolocation.getCurrentPosition((p) => ok([p.coords.latitude, p.coords.longitude]), err))";
      List<?> at = (List<?>) page.evaluate(here);
      assertEquals(52.52, num(at.get(0)));
      assertEquals(13.4, num(at.get(1)));
      l.context.setGeolocation(new Geolocation(1.0, 2.0));
      page.reload();
      assertEquals(1.0, num(((List<?>) page.evaluate(here)).get(0)));
    }
  }

  @Test
  void setOfflineFailsRequestsAndFlipsNavigatorOnline() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/network/fetcher.html");
      l.context.setOffline(true);
      assertEquals(false, page.evaluate("navigator.onLine"));
      assertEquals("failed", page.evaluate("fetch('/api/items').then(() => 'ok', () => 'failed')"));
      l.context.setOffline(false);
      assertEquals(true, page.evaluate("navigator.onLine"));
      assertEquals(200, page.evaluate("fetch('/api/items').then((r) => r.status)"));
    }
  }

  @Test
  void httpCredentialsAnswerABasicAuthChallenge() {
    try (Lab l = Lab.open(new Browser.NewContextOptions().setHttpCredentials("lab", "secret"))) {
      l.page.navigate("/basic-auth");
      assertThat(l.page.locator("#who")).hasText("signed in");
    }
  }

  @Test
  void javaScriptEnabledFalseRunsNoPageScript() {
    try (Lab l = Lab.open(new Browser.NewContextOptions().setJavaScriptEnabled(false))) {
      l.page.navigate("/page/timer.html");
      l.page.waitForTimeout(900);
      assertThat(l.page.locator("#o")).hasText("wait");
    }
  }

  @Test
  void exposeFunctionOnTheContextReachesItsPages() {
    try (Lab l = Lab.open()) {
      l.context.exposeFunction("labAdd", args -> ((Number) args[0]).longValue() + ((Number) args[1]).longValue());
      l.page.navigate("/network/headers.html");
      assertEquals(5, l.page.evaluate("window.labAdd(2, 3)"));
    }
  }

  @Test
  void extraHttpHeadersAndHasTouchFromOptions() {
    try (Lab l = Lab.open(new Browser.NewContextOptions().setExtraHTTPHeaders(Map.of("x-lab", "ctx")).setHasTouch(true))) {
      Page page = l.page;
      page.navigate("/network/headers.html");
      assertEquals("ctx", echoHeaders(page).get("x-lab"));
      assertEquals(true, page.evaluate("'ontouchstart' in window"));
    }
  }

  // --- mobile ---------------------------------------------------------------

  @Test
  void isMobileLaysAPageWithoutAViewportTagOut980PxWide() {
    try (Lab l = Lab.open(new Browser.NewContextOptions().setIsMobile(true).setHasTouch(true))) {
      Page page = l.page;
      page.setViewportSize(390, 664);
      page.navigate("/actions/click.html");
      expectPoll(() -> page.evaluate("window.innerWidth")).toEqual(980);
      page.setContent(
          "<meta name=\"viewport\" content=\"width=device-width\"><button onclick=\"this.textContent='hit'\" style=\"margin-left:300px\">go</button>");
      expectPoll(() -> page.evaluate("window.innerWidth")).toEqual(390);
      Locator button = page.getByRole(AriaRole.BUTTON);
      button.click();
      assertThat(button).hasText("hit");
    }
  }

  @Test
  void browserVersionAndConnection() {
    try (Lab l = Lab.open()) {
      assertNotEquals("", l.browser.version());
      assertTrue(l.browser.isConnected());
      assertFalse(l.browser.version().isEmpty());
    }
  }
}
