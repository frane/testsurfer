package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Page;
import dev.testsurfer.Request;
import dev.testsurfer.Response;
import dev.testsurfer.Route;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.Cookie;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import java.util.TreeMap;
import org.junit.jupiter.api.Test;

/** lab/tests/network.spec.ts */
class NetworkTest {
  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  void routeFulfillWithJson() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route("**/api/items", r -> r.fulfill(new Route.FulfillOptions().setJson(Map.of("items", List.of("mocked")))));
      page.navigate("/network/fetcher.html");
      page.getByRole(AriaRole.BUTTON, name("Load")).click();
      assertThat(page.getByRole(AriaRole.LISTITEM)).hasText(new String[] {"mocked"});
    }
  }

  @Test
  @SuppressWarnings("unchecked")
  void routeFetchAndModifyTheResponse() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route(
          "**/api/items",
          r -> {
            Response res = r.fetch();
            Map<String, Object> body = (Map<String, Object>) res.json();
            ((List<Object>) body.get("items")).add("extra");
            r.fulfill(new Route.FulfillOptions().setResponse(res).setJson(body));
          });
      page.navigate("/network/fetcher.html");
      page.getByRole(AriaRole.BUTTON, name("Load")).click();
      assertThat(page.getByRole(AriaRole.LISTITEM)).hasCount(4);
    }
  }

  @Test
  void routeAbort() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route("**/api/items", Route::abort);
      page.navigate("/network/fetcher.html");
      page.getByRole(AriaRole.BUTTON, name("Load")).click();
      assertThat(page.locator("#err")).hasText("failed");
    }
  }

  @Test
  void routeContinueWithAnAddedHeader() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route(
          "**/api/echo-headers",
          r -> {
            Map<String, String> headers = new TreeMap<>(r.request().headers());
            headers.put("x-lab", "yes");
            r.resume(new Route.ResumeOptions().setHeaders(headers));
          });
      page.navigate("/network/headers.html");
      page.getByRole(AriaRole.BUTTON, name("Send")).click();
      assertThat(page.locator("#o")).hasText("yes");
    }
  }

  @Test
  void setExtraHttpHeaders() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.setExtraHTTPHeaders(Map.of("x-lab", "extra"));
      page.navigate("/network/headers.html");
      page.getByRole(AriaRole.BUTTON, name("Send")).click();
      assertThat(page.locator("#o")).hasText("extra");
    }
  }

  @Test
  void waitForResponseAndRequestEvents() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/network/fetcher.html");
      List<String> seen = Collections.synchronizedList(new ArrayList<>());
      page.onRequest(r -> seen.add(r.url()));
      Response res = page.waitForResponse("**/api/items", () -> page.getByRole(AriaRole.BUTTON, name("Load")).click());
      assertEquals(200, res.status());
      assertEquals(Map.of("items", List.of("alpha", "bravo", "charlie")), res.json());
      assertTrue(seen.stream().anyMatch(u -> u.endsWith("/api/items")));
    }
  }

  @Test
  void aRoutedDocument() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route("**/network/virtual.html", r -> r.fulfill(new Route.FulfillOptions().setBody("<h1>Made up</h1>").setContentType("text/html")));
      page.navigate("/network/virtual.html");
      assertThat(page.getByRole(AriaRole.HEADING)).hasText("Made up");
    }
  }

  @Test
  void anAbortedImage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.route("**/*.png", Route::abort);
      page.navigate("/network/image.html");
      assertThat(page.locator("#o")).hasText("error");
    }
  }

  @Test
  void gotoFollowsRedirectsAndReturnsTheFinalResponse() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      Response res = page.navigate("/redirect");
      assertNotNull(res, "a response");
      assertTrue(res.url().endsWith("/network/landed.html"), res.url());
      Request from = res.request().redirectedFrom();
      assertNotNull(from, "a redirect led here");
      assertTrue(from.url().endsWith("/redirect-2"), from.url());
      assertThat(page.getByRole(AriaRole.HEADING)).hasText("Landed");
    }
  }

  @Test
  void cookiesSetByTheServerAndAddCookies() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      l.context.addCookies(List.of(new Cookie("pre", "set").setUrl(FixtureServer.origin() + "/")));
      page.navigate("/network/cookie.html");
      page.getByRole(AriaRole.BUTTON, name("Cookie")).click();
      assertThat(page.locator("#o")).containsText("lab=1");
      assertThat(page.locator("#o")).containsText("pre=set");
    }
  }
}
