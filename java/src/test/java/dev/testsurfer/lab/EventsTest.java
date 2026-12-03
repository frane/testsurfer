package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.expectPoll;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Download;
import dev.testsurfer.Event;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import java.io.IOException;
import java.nio.file.Files;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

/** lab/tests/events.spec.ts */
class EventsTest {
  @Test
  void downloadFromALinkAndFromABlob() throws IOException {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/download.html");
      Download d1 = page.waitForDownload(() -> page.getByText("Download the report").click());
      assertEquals("report.txt", d1.suggestedFilename());
      assertEquals("lab report", Files.readString(d1.path()));
      Download d2 = page.waitForDownload(() -> page.getByRole(AriaRole.BUTTON, new Page.GetByRoleOptions().setName("Save a blob")).click());
      assertEquals("made.txt", d2.suggestedFilename());
      assertEquals("made here", Files.readString(d2.path()));
    }
  }

  @Test
  void loadDomcontentloadedAndFramenavigated() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      List<String> seen = Collections.synchronizedList(new ArrayList<>());
      page.onDOMContentLoaded(p -> seen.add("dom"));
      page.onLoad(p -> seen.add("load"));
      page.onFrameNavigated(
          f -> {
            String u = f.url();
            int s = u.indexOf("://");
            int slash = s < 0 ? -1 : u.indexOf('/', s + 3);
            seen.add("nav " + (slash < 0 ? "" : u.substring(slash)));
          });
      page.navigate("/page/nav-a.html");
      expectPoll(() -> seen.contains("load") && seen.contains("dom")).withTimeout(5000).toEqual(true);
      assertTrue(seen.contains("nav /page/nav-a.html"), seen.toString());
    }
  }

  @Test
  void onEventDeliversEveryEventIncludingOtherShimRows() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      List<Event> seen = Collections.synchronizedList(new ArrayList<>());
      List<String> ctxSeen = Collections.synchronizedList(new ArrayList<>());
      java.util.function.Consumer<Event> record = seen::add;
      List<String> marker = Collections.synchronizedList(new ArrayList<>());
      page.onEvent(record);
      page.onEvent(e -> { if (e.other() != null) marker.add(String.valueOf(e.other().get("t"))); });
      l.context.onEvent(e -> ctxSeen.add(e.name()));
      page.navigate("/page/nav-a.html");
      // A row the shims queue with a type no event has: it arrives as "other", its JSON intact.
      page.evaluate("() => { window.__ts.ev.push({ t: 'labCustom', n: 7 }); console.log('logged'); return null; }");
      expectPoll(() -> seen.stream().anyMatch(e -> e.name().equals("other") && "labCustom".equals(e.other().get("t")))).toEqual(true);
      Map<String, Object> row = seen.stream().filter(e -> e.name().equals("other")).findFirst().orElseThrow().other();
      assertEquals(7, row.get("n"));
      expectPoll(() -> seen.stream().anyMatch(e -> e.consoleMessage() != null && e.consoleMessage().text().equals("logged"))).toEqual(true);
      assertTrue(seen.stream().anyMatch(e -> e.request() != null && e.request().url().endsWith("/page/nav-a.html")), seen.toString());
      assertTrue(seen.stream().anyMatch(e -> e.name().equals("load") && e.page() == page), seen.toString());
      assertTrue(ctxSeen.contains("request"), ctxSeen.toString());
      // A typed accessor of another kind gives null.
      Event any = seen.get(0);
      assertTrue(any.name().equals("request") || any.request() == null);
      // offEvent stops one listener; the other still hears the next row.
      page.offEvent(record);
      page.evaluate("() => { window.__ts.ev.push({ t: 'labAfter' }); return null; }");
      expectPoll(() -> marker.contains("labAfter")).toEqual(true);
      assertTrue(seen.stream().noneMatch(e -> e.other() != null && "labAfter".equals(e.other().get("t"))));
    }
  }
}
