package dev.testsurfer.lab;

import static dev.testsurfer.PlaywrightAssertions.assertThat;
import static org.junit.jupiter.api.Assertions.assertEquals;
import static org.junit.jupiter.api.Assertions.assertSame;
import static org.junit.jupiter.api.Assertions.assertTrue;

import dev.testsurfer.Frame;
import dev.testsurfer.FrameLocator;
import dev.testsurfer.Page;
import dev.testsurfer.options.AriaRole;
import java.util.regex.Pattern;
import org.junit.jupiter.api.Test;

/** lab/tests/frames-shadow-popups.spec.ts (frames, popups and shadow DOM) */
class FramesTest {
  private static Page.GetByRoleOptions name(String n) {
    return new Page.GetByRoleOptions().setName(n);
  }

  @Test
  void frameLocatorIntoASameOriginIframe() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/frames/same-origin.html");
      FrameLocator f = page.frameLocator("iframe[title=\"Inner\"]");
      f.getByLabel("Frame input").fill("lab");
      f.getByRole(AriaRole.BUTTON, name("Greet")).click();
      assertThat(f.locator("#o")).hasText("hi lab");
    }
  }

  @Test
  void nestedIframes() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/frames/nested.html");
      FrameLocator deep = page.frameLocator("iframe[title=\"Middle\"]").frameLocator("iframe[title=\"Deepest\"]");
      deep.getByRole(AriaRole.BUTTON, name("Greet")).click();
      assertThat(deep.locator("#o")).hasText("hi ");
    }
  }

  @Test
  void srcdocIframe() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/frames/srcdoc.html");
      FrameLocator f = page.frameLocator("iframe[title=\"Srcdoc\"]");
      f.getByRole(AriaRole.BUTTON).click();
      assertThat(f.getByRole(AriaRole.BUTTON)).hasText("pressed");
    }
  }

  @Test
  void framesAndFrameEvaluate() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/frames/same-origin.html");
      page.waitForLoadState();
      Frame frame = page.frames().stream().filter(f -> f.url().endsWith("/frames/inner.html")).findFirst().orElseThrow();
      assertEquals("inner", frame.evaluate("document.title"));
    }
  }

  @Test
  void aCrossOriginIframe() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/frames/cross-origin.html");
      FrameLocator f = page.frameLocator("iframe[title=\"Other origin\"]");
      f.getByLabel("Frame input").fill("x");
      f.getByRole(AriaRole.BUTTON, name("Greet")).click();
      assertThat(f.locator("#o")).hasText("hi x");
    }
  }

  // --- popups --------------------------------------------------------------

  @Test
  void windowOpenGivesAPopupWithAnOpener() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/popups/opener.html");
      Page popup = page.waitForPopup(() -> page.getByRole(AriaRole.BUTTON, name("Open window")).click());
      popup.waitForLoadState();
      assertThat(popup.getByRole(AriaRole.HEADING)).hasText("Child window");
      assertThat(popup.locator("#o")).hasText("has opener");
      assertSame(page, popup.opener(), "the opener is the page");
    }
  }

  @Test
  void targetBlankOpensANewPageInTheContext() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/popups/opener.html");
      Page child = l.context.waitForPage(() -> page.getByRole(AriaRole.LINK, name("New tab link")).click());
      child.waitForLoadState();
      assertThat(child).hasURL(Pattern.compile("child\\.html$"));
      assertThat(page).hasURL(Pattern.compile("opener\\.html$"));
    }
  }

  @Test
  void aPopupThatClosesItself() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/popups/opener.html");
      Page popup = page.waitForPopup(() -> page.getByRole(AriaRole.BUTTON, name("Open window")).click());
      popup.waitForLoadState();
      popup.waitForClose(() -> popup.getByRole(AriaRole.BUTTON, name("Close me")).click());
      assertTrue(popup.isClosed());
    }
  }

  @Test
  void slottedContentAndShadowButtons() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/shadow/slots.html");
      assertThat(page.getByRole(AriaRole.HEADING, name("Slotted title"))).isVisible();
      assertThat(page.getByRole(AriaRole.BUTTON, name("Card action"))).isVisible();
    }
  }

  @Test
  void aFormInsideACustomElement() {
    try (Lab l = Lab.open()) {
      Page page = l.page;
      page.navigate("/shadow/form.html");
      page.getByLabel("User").fill("ada");
      page.getByRole(AriaRole.BUTTON, name("Sign in")).click();
      assertThat(page.getByText("hi ada")).isVisible();
    }
  }
}
