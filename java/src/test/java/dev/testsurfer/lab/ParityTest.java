package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Page;
import dev.testsurfer.Response;
import dev.testsurfer.Route;
import dev.testsurfer.options.ColorScheme;
import dev.testsurfer.options.Contrast;
import dev.testsurfer.options.Cookie;
import java.util.Base64;
import java.util.List;
import java.util.Map;
import java.util.stream.Collectors;
import org.junit.jupiter.api.Test;

/** lab/tests/parity.spec.ts (the worker-fixture cases test Playwright's runner, not the browser API) */
class ParityTest {
  @Test
  void routeAnImageOnALoopbackHost() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      byte[] pixel = Base64.getDecoder().decode("R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7");
      page.route("**/parity/missing.png", r -> r.fulfill(new Route.FulfillOptions().setBodyBytes(pixel).setContentType("image/gif")));
      page.waitForRequest("**/parity/missing.png", () -> page.navigate("/parity/image.html"));
      assertThat(page.locator("#state")).hasText("loaded 1");
    }
  }

  @Test
  void mouseWheelIsATrustedWheelThatScrollsTheBox() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/parity/wheel.html");
      page.mouse().move(150, 100);
      page.mouse().wheel(0, 300);
      assertThat(page.locator("#log")).hasText("trusted down");
      expectPoll(() -> ((Number) page.locator("#box").evaluate("(b) => b.scrollTop")).doubleValue() > 0).toEqual(true);
      assertEquals(0.0, ((Number) page.evaluate("window.scrollY")).doubleValue());
    }
  }

  @Test
  @SuppressWarnings("unchecked")
  void pageRequestSharesTheContextCookiesBothWays() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/network/cookie.html");
      l.context.addCookies(List.of(new Cookie("from_test", "1").setUrl(FixtureServer.origin() + "/")));
      Map<String, Object> echoed = (Map<String, Object>) page.request().get("/cookies").json();
      assertTrue(String.valueOf(echoed.get("cookie")).contains("from_test=1"), echoed.toString());
      page.request().get("/set-cookie");
      List<String> names = l.context.cookies().stream().map(c -> c.name).collect(Collectors.toList());
      assertTrue(names.contains("lab"), names.toString());
      assertTrue(((String) page.evaluate("document.cookie")).contains("lab=1"));
    }
  }

  @Test
  void cookiesClearCookiesAndAnHttpOnlyCookie() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/network/cookie.html");
      String url = page.url();
      l.context.addCookies(List.of(new Cookie("ho", "x").setUrl(url).setHttpOnly(true), new Cookie("js", "y").setUrl(url)));
      List<Cookie> jar = l.context.cookies(url);
      assertTrue(jar.stream().anyMatch(c -> c.name.equals("ho") && c.httpOnly));
      assertFalse(((String) page.evaluate("document.cookie")).contains("ho="));
      l.context.clearCookies(new BrowserContext.ClearCookiesOptions().setName("js"));
      List<String> names = l.context.cookies().stream().map(c -> c.name).collect(Collectors.toList());
      assertEquals(List.of("ho"), names);
      l.context.clearCookies();
      assertTrue(l.context.cookies().isEmpty());
    }
  }

  @Test
  void storageStateCarriesCookiesAndLocalStorageToANewContext() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/storage.html");
      page.evaluate("localStorage.setItem('kept', 'yes')");
      l.context.addCookies(List.of(new Cookie("kept", "yes").setUrl(page.url())));
      String state = l.context.storageState();
      BrowserContext next = l.browser.newContext(new Browser.NewContextOptions().setStorageState(state));
      Page p2 = next.newPage();
      p2.navigate(page.url());
      assertEquals("yes", p2.evaluate("localStorage.getItem('kept')"));
      assertTrue(((String) p2.evaluate("document.cookie")).contains("kept=yes"));
      next.close();
    }
  }

  @Test
  void emulateMediaReachesACrossOriginStylesheet() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/parity/media.html");
      page.emulateMedia(new Page.EmulateMediaOptions().setColorScheme(ColorScheme.LIGHT));
      expectPoll(() -> page.evaluate("getComputedStyle(document.body).backgroundColor")).toEqual("rgb(255, 255, 255)");
      page.emulateMedia(new Page.EmulateMediaOptions().setColorScheme(ColorScheme.DARK));
      expectPoll(() -> page.evaluate("getComputedStyle(document.body).backgroundColor")).toEqual("rgb(0, 0, 0)");
    }
  }

  @Test
  void emulateMediaContrast() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/parity/media.html");
      String more = "matchMedia('(prefers-contrast: more)').matches";
      page.emulateMedia(new Page.EmulateMediaOptions().setContrast(Contrast.MORE));
      assertEquals(true, page.evaluate(more));
      page.emulateMedia(new Page.EmulateMediaOptions().setContrast(Contrast.NO_PREFERENCE));
      assertEquals(false, page.evaluate(more));
    }
  }

  @Test
  void aResponseTheServiceWorkerBuildsIsReported() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      // A non-loopback name: WebKit on macOS gives loopback pages no service workers under interception.
      String origin = FixtureServer.origin();
      String port = origin.substring(origin.lastIndexOf(':') + 1);
      page.navigate("http://sw.localhost:" + port + "/parity/sw.html");
      assertThat(page.locator("#state")).hasText("ready");
      Object[] got = new Object[1];
      Response r = page.waitForResponse("**/parity/built", () -> got[0] = page.evaluate("window.ask()"));
      assertEquals("from the worker", got[0]);
      assertTrue(r.fromServiceWorker());
      assertEquals("from the worker", r.text());
    }
  }
}
