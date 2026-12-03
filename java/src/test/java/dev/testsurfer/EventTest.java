package dev.testsurfer;

import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNull;

import java.util.List;
import java.util.Map;
import org.junit.jupiter.api.Test;

class EventTest {
  @Test
  void typedAccessorsAnswerOnlyForTheirKind() {
    Event other = new Event("other", Json.obj("t", "labCustom"));
    assertEquals("other", other.name());
    assertEquals(Map.of("t", "labCustom"), other.other());
    assertNull(other.request());
    assertNull(other.page());
    PageError err = new PageError("Error", "boom", "");
    Event e = new Event("pageerror", err);
    assertEquals(err, e.pageError());
    assertNull(e.other());
    ConsoleMessage m = new ConsoleMessage("log", "hi", List.of(), null, null);
    assertEquals(m, new Event("console", m).consoleMessage());
  }
}
