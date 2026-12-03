package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Json;
import dev.testsurfer.Page;
import dev.testsurfer.Tracing;
import dev.testsurfer.options.AriaRole;
import java.io.ByteArrayInputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.nio.file.Path;
import java.util.ArrayList;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import org.junit.jupiter.api.Test;

/** lab/tests/tracing.spec.ts */
class TracingTest {
  private static Map<String, String> unzip(byte[] zip) throws IOException {
    Map<String, String> out = new LinkedHashMap<>();
    try (ZipInputStream z = new ZipInputStream(new ByteArrayInputStream(zip))) {
      ZipEntry e;
      while ((e = z.getNextEntry()) != null) {
        out.put(e.getName(), new String(z.readAllBytes(), StandardCharsets.UTF_8));
      }
    }
    return out;
  }

  private static String get(Map<String, String> files, String suffix) {
    return files.entrySet().stream().filter(e -> e.getKey().endsWith(suffix)).map(Map.Entry::getValue).findFirst().orElse("");
  }

  @Test
  void tracingWritesATraceWithActionsScreenshotsAndNetwork() throws IOException {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      String keep = System.getenv("KEEP_TRACE");
      Path file = keep != null ? Path.of(keep) : Lab.tempDir("lab-trace").resolve("trace.zip");
      l.context.tracing().start(new Tracing.StartOptions().setScreenshots(true));
      page.navigate("/network/fetcher.html");
      page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Load")).click();
      assertThat(page.getByRole(AriaRole.LISTITEM)).hasCount(3);
      l.context.tracing().stop(new Tracing.StopOptions().setPath(file));
      Map<String, String> files = unzip(Files.readAllBytes(file));
      List<Object> events = new ArrayList<>();
      for (String line : get(files, ".trace").split("\n")) {
        if (!line.isBlank()) {
          events.add(Json.parse(line));
        }
      }
      assertEquals("context-options", ((Map<?, ?>) events.get(0)).get("type"));
      assertTrue(events.stream().anyMatch(e -> "before".equals(((Map<?, ?>) e).get("type")) && "click".equals(((Map<?, ?>) e).get("method"))));
      assertTrue(events.stream().anyMatch(e -> "screencast-frame".equals(((Map<?, ?>) e).get("type"))));
      assertTrue(get(files, ".network").contains("/api/items"));
    }
  }
}
