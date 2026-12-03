package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertThrows;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.AssertionFailedError;
import dev.testsurfer.Locator;
import dev.testsurfer.Page;
import dev.testsurfer.Snapshots;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import org.junit.jupiter.api.Test;

/**
 * hasScreenshot and matchSnapshot, as test/screenshot.test.ts checks them for
 * Node: a missing baseline is written and fails, the same page then matches,
 * and a changed page fails with a diff.
 */
class ScreenshotTest {
  @Test
  void screenshotsMatchTheirBaselines() {
    Path dir = Lab.tempDir("ts-shots");
    System.setProperty("testsurfer.snapshotDir", dir.resolve("baselines").toString());
    System.setProperty("testsurfer.outputDir", dir.resolve("results").toString());
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.setContent("<div id=box style='width:80px;height:40px;background:#08f'></div>");
      Snapshots.Options opts = new Snapshots.Options().setTimeout(2000);
      Locator box = page.locator("#box");

      AssertionFailedError first = assertThrows(AssertionFailedError.class, () -> assertThat(box).hasScreenshot("box.png", opts));
      assertTrue(first.getMessage().contains("no baseline; wrote"), first.getMessage());
      assertThat(box).hasScreenshot("box.png", opts);
      assertThrows(AssertionFailedError.class, () -> assertThat(page).hasScreenshot("whole.png", opts));
      assertThat(page).hasScreenshot("whole.png", opts);

      page.evaluate("document.getElementById('box').style.background = '#f80'");
      AssertionFailedError changed = assertThrows(AssertionFailedError.class, () -> assertThat(box).hasScreenshot("box.png", opts));
      assertTrue(changed.getMessage().contains("pixels differ"), changed.getMessage());
      assertTrue(Files.exists(dir.resolve("results").resolve("box-actual.png")));
      assertTrue(Files.exists(dir.resolve("results").resolve("box-diff.png")));

      // Bytes that are not images compare byte for byte.
      byte[] hello = "hello".getBytes(StandardCharsets.UTF_8);
      assertThrows(AssertionFailedError.class, () -> Snapshots.matchSnapshot(hello, "greeting.txt"));
      Snapshots.matchSnapshot(hello, "greeting.txt");
      assertThrows(AssertionFailedError.class, () -> Snapshots.matchSnapshot("bye".getBytes(StandardCharsets.UTF_8), "greeting.txt"));
    } finally {
      System.clearProperty("testsurfer.snapshotDir");
      System.clearProperty("testsurfer.outputDir");
    }
  }
}
