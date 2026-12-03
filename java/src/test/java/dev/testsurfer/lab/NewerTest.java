package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertFalse;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.APIRequest;
import dev.testsurfer.APIRequestContext;
import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Locator;
import dev.testsurfer.Page;
import dev.testsurfer.TestsurferException;
import dev.testsurfer.options.Cookie;
import dev.testsurfer.options.FilePayload;
import java.nio.charset.StandardCharsets;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

/** lab/tests/newer.spec.ts */
class NewerTest {
  @Test
  void consoleMessagesPageErrorsAndRequests() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-a.html");
      page.evaluate("() => { console.log('one'); console.warn('two'); setTimeout(() => { throw new Error('boom'); }, 0); }");
      expectPoll(() -> page.pageErrors().stream().anyMatch(e -> e.message().equals("boom"))).toEqual(true);
      assertTrue(page.consoleMessages().stream().anyMatch(m -> m.text().equals("one")));
      assertEquals("warning", page.consoleMessages().stream().filter(m -> m.text().equals("two")).findFirst().orElseThrow().type());
      page.evaluate("fetch('/api/items').then(() => null)");
      expectPoll(() -> page.requests().stream().anyMatch(r -> r.url().endsWith("/api/items"))).toEqual(true);
    }
  }

  @Test
  void pageLocalStorageAndSessionStorage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/storage.html");
      page.localStorage().setItem("k", "v");
      assertEquals("v", page.localStorage().getItem("k"));
      assertEquals("v", page.evaluate("localStorage.getItem('k')"));
      page.sessionStorage().setItem("s", "1");
      assertEquals("1", page.sessionStorage().items().get("s"));
      page.localStorage().clear();
      assertTrue(page.localStorage().items().isEmpty());
    }
  }

  @Test
  @SuppressWarnings("unchecked")
  void requestNewContextKeepsItsOwnCookies() {
    APIRequestContext api = APIRequest.newContext(new APIRequest.NewContextOptions().setBaseURL(FixtureServer.origin()));
    try {
      api.get("/set-cookie");
      Map<String, Object> echoed = (Map<String, Object>) api.get("/cookies").json();
      assertTrue(String.valueOf(echoed.get("cookie")).contains("lab=1"), echoed.toString());
      assertTrue(api.cookies().stream().anyMatch(c -> c.name.equals("lab")));
      assertTrue(api.storageState().contains("\"lab\""));
    } finally {
      api.dispose();
    }
  }

  @Test
  void locatorNormalizeAndLocatorDrop() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/dropzone.html");
      Locator n = page.locator("#zone").normalize();
      assertThat(n).hasText("Drop here");
      FilePayload file = new FilePayload("n.txt", "text/plain", "hey".getBytes(StandardCharsets.UTF_8));
      page.locator("#zone").drop(new Locator.DropOptions().setFiles(file).setData("text/plain", "plain"));
      assertThat(page.locator("#out")).hasText("n.txt:hey|plain");
    }
  }

  @Test
  void pageEvalReadsTheFirstMatchPageEvalAllOfThem() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.setContent("<ul><li>a</li><li>b</li><li>c</li></ul>");
      assertEquals("a", page.evalOnSelector("li", "(e) => e.textContent"));
      assertEquals("abc", page.evalOnSelectorAll("li", "(es) => es.map((e) => e.textContent).join('')"));
      TestsurferException err = assertThrows(TestsurferException.class, () -> page.evalOnSelector("p", "(e) => e.textContent"));
      assertTrue(err.getMessage().contains("page.$eval: Failed to find element matching selector \"p\""), err.getMessage());
    }
  }

  @Test
  void chromiumOnlyApisFailAsOnPlaywrightWebkit() {
    try (Lab l = Lab.open()) {
      TestsurferException err = assertThrows(TestsurferException.class, () -> l.page.pdf());
      assertTrue(err.getMessage().toLowerCase().contains("only supported"), err.getMessage());
    }
  }

  @Test
  void launchPersistentContextKeepsCookiesAndStorageInItsDirectory() {
    Path dir = Lab.tempDir("lab-profile");
    String url = FixtureServer.origin() + "/page/storage.html";
    BrowserContext a = Browser.launchPersistentContext(dir, new Browser.LaunchOptions(), new Browser.NewContextOptions());
    Page p1 = a.newPage();
    p1.navigate(url);
    p1.evaluate("localStorage.setItem('kept', 'yes')");
    double later = System.currentTimeMillis() / 1000.0 + 3600;
    a.addCookies(List.of(new Cookie("kept", "yes").setUrl(url).setExpires(Math.floor(later)), new Cookie("session", "gone").setUrl(url)));
    a.close();
    BrowserContext b = Browser.launchPersistentContext(dir, new Browser.LaunchOptions(), new Browser.NewContextOptions());
    try {
      Page p2 = b.newPage();
      p2.navigate(url);
      assertEquals("yes", p2.evaluate("localStorage.getItem('kept')"));
      String cookies = (String) p2.evaluate("document.cookie");
      assertTrue(cookies.contains("kept=yes"), cookies);
      assertFalse(cookies.contains("session="), cookies);
    } finally {
      b.close();
    }
  }
}
