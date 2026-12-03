package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertNotNull;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.JSHandle;
import dev.testsurfer.Js;
import dev.testsurfer.Mouse;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import dev.testsurfer.options.BoundingBox;
import java.util.List;
import java.util.Map;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

/** lab/tests/page.spec.ts */
class PageTest {
  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  // --- keyboard -----------------------------------------------------------

  // Fields only: on macOS, WebKit's Tab skips buttons and links (Safari's default).
  @Test
  void tabAndShiftTabMoveFocusBetweenFields() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/keyboard/tab-order.html");
      page.getByLabel("First").focus();
      page.keyboard().press("Tab");
      assertThat(page.getByLabel("Second")).isFocused();
      page.keyboard().press("Shift+Tab");
      assertThat(page.getByLabel("First")).isFocused();
    }
  }

  @Test
  void shortcutsWithModifiersEscape() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/keyboard/shortcut.html");
      page.keyboard().press("ControlOrMeta+k");
      assertThat(page.locator("#o")).hasText("palette");
      page.keyboard().press("Escape");
      assertThat(page.locator("#o")).hasText("closed");
    }
  }

  @Test
  void backspaceAndSelectAllEditing() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/keyboard/editing.html");
      var field = page.getByLabel("Text");
      field.fill("abcdef");
      field.press("Backspace");
      assertThat(field).hasValue("abcde");
      page.keyboard().press("ControlOrMeta+a");
      page.keyboard().type("new");
      assertThat(field).hasValue("new");
    }
  }

  @Test
  void arrowKeysInAListbox() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/keyboard/arrows.html");
      page.getByRole(AriaRole.LISTBOX).focus();
      page.keyboard().press("ArrowDown");
      page.keyboard().press("ArrowDown");
      assertThat(page.getByRole(AriaRole.OPTION, name("Three"))).hasAttribute("aria-selected", "true");
    }
  }

  // --- page ---------------------------------------------------------------

  @Test
  void evaluateWithArgumentsOfManyTypes() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-b.html");
      Object r =
          page.evaluate(
              "({ d, n, re, nested }) => ({ year: d.getUTCFullYear(), big: n + 1n, flags: re.flags, deep: nested.a[1].b, back: new Date(0) })",
              Map.of(
                  "d", Js.date("2024-01-01T00:00:00.000Z"),
                  "n", Js.bigint("41"),
                  "re", Js.regex("x", "gi"),
                  "nested", Map.of("a", List.of(0, Map.of("b", "ok")))));
      // A BigInt comes back as its digits, a Date as its ISO string.
      assertEquals(Map.of("year", 2024, "big", "42", "flags", "gi", "deep", "ok", "back", "1970-01-01T00:00:00.000Z"), r);
    }
  }

  @Test
  void exposeFunctionAndAddInitScript() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.exposeFunction("double", args -> ((Number) args[0]).longValue() * 2);
      page.addInitScript("window.early = 'before page scripts';");
      page.navigate("/page/nav-b.html");
      assertEquals("before page scripts", page.evaluate("window.early"));
      assertEquals(42, page.evaluate("window.double(21)"));
    }
  }

  @Test
  void dialogsConfirmAndPrompt() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/dialogs.html");
      page.onceDialog(d -> d.accept());
      page.getByRole(AriaRole.BUTTON, name("Confirm")).click();
      assertThat(page.locator("#o")).hasText("yes");
      page.onceDialog(d -> d.accept("Ada"));
      page.getByRole(AriaRole.BUTTON, name("Prompt")).click();
      assertThat(page.locator("#o")).hasText("Ada");
    }
  }

  @Test
  void evaluateHandleAndJsHandle() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-b.html");
      JSHandle h = page.evaluateHandle("() => document.querySelector('h1')");
      assertEquals("B", h.evaluate("(el) => el.textContent"));
    }
  }

  @Test
  void setContentAndContent() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.setContent("<main><p>Set from the test</p></main>");
      assertThat(page.getByText("Set from the test")).isVisible();
      assertTrue(page.content().contains("<main>"));
    }
  }

  @Test
  void backForwardReloadWaitForUrl() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/nav-a.html");
      page.getByRole(AriaRole.LINK, name("To B")).click();
      page.waitForURL("**/nav-b.html");
      page.goBack();
      assertThat(page).hasURL(Pattern.compile("nav-a\\.html$"));
      page.goForward();
      assertThat(page).hasURL(Pattern.compile("nav-b\\.html$"));
      page.reload();
      assertThat(page.getByRole(AriaRole.HEADING)).hasText("B");
    }
  }

  @Test
  void waitForFunction() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/timer.html");
      page.waitForFunction("window.ready === true", new Page.WaitForFunctionOptions().setTimeout(10_000));
      assertThat(page.locator("#o")).hasText("ready");
    }
  }

  private static long pngWidth(byte[] png) {
    return ((png[16] & 0xffL) << 24) | ((png[17] & 0xffL) << 16) | ((png[18] & 0xffL) << 8) | (png[19] & 0xffL);
  }

  @Test
  void screenshotsElementAndPage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.setViewportSize(400, 300);
      page.navigate("/page/visual.html");
      double dpr = ((Number) page.evaluate("devicePixelRatio")).doubleValue();
      byte[] shot = page.locator("#box").screenshot();
      assertEquals("PNG", new String(shot, 1, 3, java.nio.charset.StandardCharsets.US_ASCII));
      assertEquals(120.0 * dpr, (double) pngWidth(shot));
      byte[] full = page.screenshot();
      assertEquals(400.0 * dpr, (double) pngWidth(full));
      BoundingBox b = page.locator("#box").boundingBox();
      assertNotNull(b, "rendered");
      assertEquals(120.0, b.width);
      assertEquals(80.0, b.height);
    }
  }

  @Test
  void eachTestStartsWithItsOwnStorage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/storage.html");
      assertThat(page.locator("#o")).hasText("empty");
      page.getByRole(AriaRole.BUTTON, name("Save")).click();
      page.reload();
      assertThat(page.locator("#o")).hasText("had v");
    }
  }

  @Test
  void aSecondTestSeesNoneOfTheFirstOnesStorage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/storage.html");
      assertThat(page.locator("#o")).hasText("empty");
    }
  }

  @Test
  void aSecondPageInTheSameContextSharesStorage() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/page/storage.html");
      page.getByRole(AriaRole.BUTTON, name("Save")).click();
      Page other = l.context.newPage();
      other.navigate("/page/storage.html");
      assertThat(other.locator("#o")).hasText("had v");
    }
  }

  // --- pointer ------------------------------------------------------------

  @Test
  void mouseClickAtCoordinatesOnACanvas() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/canvas/draw.html");
      BoundingBox b = page.locator("#c").boundingBox();
      assertNotNull(b, "the canvas is rendered");
      page.mouse().click(b.x + 50, b.y + 40);
      assertThat(page.locator("#o")).hasAttribute("data-click", Pattern.compile("^(49|50|51),(39|40|41)$"));
    }
  }

  @Test
  void mouseDragDrawsAStroke() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/canvas/draw.html");
      BoundingBox b = page.locator("#c").boundingBox();
      assertNotNull(b, "the canvas is rendered");
      Mouse mouse = page.mouse();
      mouse.move(b.x + 20, b.y + 20);
      mouse.down();
      mouse.move(b.x + 200, b.y + 150);
      mouse.up();
      assertThat(page.locator("#o")).hasText(Pattern.compile("stroke \\d+"));
    }
  }

  @Test
  void aRangeSliderByKeyboard() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/canvas/slider.html");
      page.getByLabel("Volume").focus();
      for (int i = 0; i < 5; i++) {
        page.keyboard().press("ArrowRight");
      }
      assertThat(page.locator("#o")).hasText("5");
    }
  }
}
