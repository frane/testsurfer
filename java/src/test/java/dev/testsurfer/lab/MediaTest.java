package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Browser;
import dev.testsurfer.BrowserContext;
import dev.testsurfer.Json;
import dev.testsurfer.Disposable;
import dev.testsurfer.Page;
import dev.testsurfer.Screencast;
import dev.testsurfer.options.AriaRole;
import java.io.IOException;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.List;
import java.util.Map;
import java.util.concurrent.atomic.AtomicInteger;
import org.junit.jupiter.api.Test;

/** lab/tests/har.spec.ts (recordVideo) and screencast.spec.ts */
class MediaTest {
  private static boolean isWebm(Path path) {
    try {
      byte[] b = Files.readAllBytes(path);
      return b.length > 1000 && (b[0] & 0xff) == 0x1a && (b[1] & 0xff) == 0x45 && (b[2] & 0xff) == 0xdf && (b[3] & 0xff) == 0xa3;
    } catch (IOException e) {
      return false;
    }
  }

  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  @SuppressWarnings("unchecked")
  void recordHarWritesTheExchangesRouteFromHarAnswersFromThem() throws IOException {
    try (Lab l = Lab.open()) {
      Path file = Lab.tempDir("lab-har").resolve("items.har");
      String base = FixtureServer.origin();
      BrowserContext rec = l.browser.newContext(new Browser.NewContextOptions().setRecordHarPath(file).setRecordHarUrlFilter("**/api/**"));
      Page p1 = rec.newPage();
      p1.navigate(base + "/network/fetcher.html");
      p1.getByRole(AriaRole.BUTTON, name("Load")).click();
      assertThat(p1.getByRole(AriaRole.LISTITEM)).hasCount(3);
      rec.close();
      Map<String, Object> har = (Map<String, Object>) Json.parse(Files.readString(file));
      List<Object> entries = (List<Object>) ((Map<String, Object>) har.get("log")).get("entries");
      Map<String, Object> entry =
          (Map<String, Object>)
              entries.stream()
                  .filter(e -> String.valueOf(((Map<String, Object>) ((Map<String, Object>) e).get("request")).get("url")).endsWith("/api/items"))
                  .findFirst()
                  .orElseThrow();
      Map<String, Object> content = (Map<String, Object>) ((Map<String, Object>) entry.get("response")).get("content");
      assertTrue(String.valueOf(content.get("text")).contains("alpha"));
      content.put("text", Json.stringify(Map.of("items", List.of("from", "the", "har", "file"))));
      Files.writeString(file, Json.stringify(har));

      BrowserContext ctx = l.browser.newContext();
      Page p2 = ctx.newPage();
      p2.routeFromHAR(file, new BrowserContext.RouteFromHAROptions().setUrl("**/api/**"));
      p2.navigate(base + "/network/fetcher.html");
      p2.getByRole(AriaRole.BUTTON, name("Load")).click();
      assertThat(p2.getByRole(AriaRole.LISTITEM)).hasCount(4);
      ctx.close();
    }
  }

  @Test
  void recordVideoWritesAVideoWhenThePageCloses() {
    try (Lab l = Lab.open()) {
      Path dir = Lab.tempDir("lab-video");
      BrowserContext ctx = l.browser.newContext(new Browser.NewContextOptions().setRecordVideoDir(dir));
      Page page = ctx.newPage();
      page.navigate(FixtureServer.origin() + "/page/nav-a.html");
      page.waitForTimeout(500);
      page.close();
      Path file = page.video().path();
      assertTrue(isWebm(file), file.toString());
      assertEquals(dir, file.getParent());
      assertTrue(file.getFileName().toString().endsWith(".webm"));
      ctx.close();
    }
  }

  @Test
  void screencastFramesAVideoAndAnnotations() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      Path file = Lab.tempDir("lab-cast").resolve("cast.webm");
      AtomicInteger frames = new AtomicInteger();
      page.navigate("/actions/click.html");
      Disposable cast = page.screencast().start(new Screencast.StartOptions().setPath(file).setOnFrame(f -> frames.incrementAndGet()));
      page.screencast().showChapter("Clicking", new Screencast.ShowChapterOptions().setDescription("one button").setDuration(300));
      Disposable overlay = page.screencast().showOverlay("<b id=\"note\">note</b>");
      page.waitForTimeout(600);
      overlay.dispose();
      cast.dispose();
      assertTrue(frames.get() > 0);
      assertTrue(isWebm(file), file.toString());
    }
  }
}
